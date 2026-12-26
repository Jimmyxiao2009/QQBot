using System.Text.Json;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Host.Events;
using QQBot.OneBot.Events;
using QQBot.OneBot.Messages;
using QQBot.Transport;

namespace QQBot.Host.OneBot;

/// <summary>
/// Projects only account-bound realtime protocol events. SQLite work happens on the pump,
/// never on the protocol receive thread; both ingress and egress queues are bounded.
/// </summary>
public sealed class OneBotEventProjector : IOneBotEventSource, IAccountEventPublisher, IAsyncDisposable
{
    private const int DefaultDeduplicationWindow = 4096;
    private readonly IQQProtocol _protocol;
    private readonly AccountId _accountId;
    private readonly QQBotOneBotApiHandler _api;
    private readonly Channel<BotEvent> _ingress;
    private readonly Channel<JsonElement> _outbox;
    private readonly object _sync = new();
    private readonly LinkedList<string> _knownOrder = new();
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly int _deduplicationWindow;
    private readonly Action<Exception> _onError;
    private readonly CancellationTokenSource _lifetime = new();
    private int _pumpStarted;
    private int _disposed;
    private Task _pump = Task.CompletedTask;

    public OneBotEventProjector(IQQProtocol protocol, AccountId accountId, MessageIdStore messageIds,
        SafeResourceLoader resources, int capacity = 1024, int deduplicationWindow = DefaultDeduplicationWindow)
        : this(protocol, accountId, messageIds, resources, capacity, deduplicationWindow, null)
    {
    }

    public OneBotEventProjector(IQQProtocol protocol, AccountId accountId, MessageIdStore messageIds,
        SafeResourceLoader resources, int capacity, int deduplicationWindow, Action<Exception>? onError)
    {
        _protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        if (protocol.AccountId != accountId)
            throw new ArgumentException("The protocol instance belongs to a different account.", nameof(protocol));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (deduplicationWindow < 1) throw new ArgumentOutOfRangeException(nameof(deduplicationWindow));
        _api = new QQBotOneBotApiHandler(protocol, accountId, messageIds, resources);
        _deduplicationWindow = deduplicationWindow;
        _onError = onError ?? (_ => { });
        _ingress = Channel.CreateBounded<BotEvent>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false
        });
        _outbox = Channel.CreateBounded<JsonElement>(new BoundedChannelOptions(capacity)
        {
            SingleReader = false, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false
        });
    }

    public ChannelReader<JsonElement> Events => _outbox.Reader;
    public long DroppedIngress => _droppedIngress;
    public long DroppedOutbox => _droppedOutbox;
    public long ProjectionErrors => _projectionErrors;
    private long _droppedIngress;
    private long _droppedOutbox;
    private long _projectionErrors;

    /// <summary>Nonblocking ingress for supervisor callbacks; duplicates and overflow are discarded.</summary>
    public bool TryPublish(BotEvent botEvent)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(botEvent);
        if (botEvent.AccountId != _accountId || botEvent.DeliveryKind != DeliveryKind.Realtime) return false;
        if (!_ingress.Writer.TryWrite(botEvent))
        {
            Interlocked.Increment(ref _droppedIngress);
            return false;
        }
        EnsurePump();
        return true;
    }

    /// <summary>Convenience for HostRuntime's BotEventHostEvent stream. No account fallback exists.</summary>
    public bool TryPublish(HostEvent hostEvent) => hostEvent is BotEventHostEvent { Event: { } botEvent } && TryPublish(botEvent);

    public Task RunAsync(ChannelReader<HostEvent> source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Interlocked.Exchange(ref _pumpStarted, 1) != 0) throw new InvalidOperationException("The projector pump is already running.");
        return _pump = PumpHostAsync(source, cancellationToken);
    }

    private void EnsurePump()
    {
        if (Interlocked.Exchange(ref _pumpStarted, 1) != 0) return;
        _pump = PumpInternalAsync(_lifetime.Token);
    }

    private async Task PumpInternalAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var botEvent in _ingress.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                await ProjectAndPublishAsync(botEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (InvalidOperationException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task PumpHostAsync(ChannelReader<HostEvent> source, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await foreach (var hostEvent in source.ReadAllAsync(linked.Token).ConfigureAwait(false))
                if (hostEvent is BotEventHostEvent { Event: { } botEvent })
                    await ProjectAndPublishAsync(botEvent, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
    }

    private async Task ProjectAndPublishAsync(BotEvent botEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (botEvent.AccountId != _accountId || botEvent.DeliveryKind != DeliveryKind.Realtime) return;
        if (!TryRemember(botEvent.EventKey)) return;
        try
        {
            var projected = await ProjectAsync(botEvent, cancellationToken).ConfigureAwait(false);
            if (projected is null) { Forget(botEvent.EventKey); return; }
            var payload = OneBotEventSerializer.Serialize(projected);
            if (!_outbox.Writer.TryWrite(payload))
            {
                _outbox.Reader.TryRead(out _);
                Interlocked.Increment(ref _droppedOutbox);
                _outbox.Writer.TryWrite(payload);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            // Isolate every event, including malformed messages/storage failures. Keep the
            // identity remembered so transport redelivery cannot create an infinite retry.
            Interlocked.Increment(ref _projectionErrors);
            try { _onError(exception); }
            catch (Exception callbackError) { Interlocked.Increment(ref _projectionErrors); _ = callbackError; }
        }
    }

    private async Task<OneBotEvent?> ProjectAsync(BotEvent botEvent, CancellationToken cancellationToken)
    {
        switch (botEvent)
        {
            case MessageBotEvent messageEvent:
                var message = messageEvent.Message;
                if (message.AccountId != _accountId) return null;
                var profile = await _api.GetAccountAsync(cancellationToken).ConfigureAwait(false);
                var messageIdLong = await _api.PersistAsync(message, cancellationToken).ConfigureAwait(false);
                if (messageIdLong <= 0) return null;
                var messageId = messageIdLong;
                var segments = OneBotMessageConverter.ToOneBot(message, messageId);
                return new OneBotMessageEvent
                {
                    SelfId = LoginNumber(profile.Uin), Time = message.SentAt.ToUnixTimeSeconds(), PostType = "message",
                    MessageType = message.ChatId.IsGroup ? "group" : "private",
                    SubType = message.ChatId.IsGroup ? "normal" : "other",
                    MessageId = messageId, UserId = message.IsMine ? LoginNumber(profile.Uin) : LoginNumber(message.SenderId),
                    GroupId = message.ChatId.IsGroup ? LoginNumber(message.ChatId.PeerId) : null,
                    Message = CqCodec.ToJsonElement(segments), RawMessage = CqCodec.Serialize(segments),
                    Sender = new OneBotSender
                    {
                        UserId = message.IsMine ? LoginNumber(profile.Uin) : LoginNumber(message.SenderId),
                        Nickname = message.SenderName
                    }
                };
            case NoticeBotEvent { NoticeKind: BotNoticeKind.FriendRequest } notice:
                return await ProjectFriendRequestAsync(notice, cancellationToken).ConfigureAwait(false);
            default:
                return null;
        }
    }

    private async Task<OneBotRequestEvent?> ProjectFriendRequestAsync(NoticeBotEvent notice, CancellationToken cancellationToken)
    {
        if (notice.Data.ValueKind != JsonValueKind.Object ||
            !notice.Data.TryGetProperty("request_id", out var requestIdElement) ||
            requestIdElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(requestIdElement.GetString())) return null;
        var request = await _api.ResolveFriendRequestAsync(requestIdElement.GetString()!, cancellationToken).ConfigureAwait(false);
        var profile = await _api.GetAccountAsync(cancellationToken).ConfigureAwait(false);
        return new OneBotRequestEvent
        {
            SelfId = LoginNumber(profile.Uin), Time = notice.OccurredAt.ToUnixTimeSeconds(), PostType = "request",
            RequestType = "friend", SubType = null, UserId = LoginNumber(request.Uin), Comment = request.Message,
            Flag = request.RequestId,
            QuickOperations = new OneBotQuickOperations { Approve = true, Remark = request.Uin }
        };
    }

    private bool TryRemember(string eventKey)
    {
        lock (_sync)
        {
            if (!_known.Add(eventKey)) return false;
            _knownOrder.AddLast(eventKey);
            while (_knownOrder.Count > _deduplicationWindow)
            {
                var oldest = _knownOrder.First!;
                _knownOrder.RemoveFirst();
                _known.Remove(oldest.Value);
            }
            return true;
        }
    }

    private void Forget(string eventKey)
    {
        lock (_sync)
        {
            if (!_known.Remove(eventKey)) return;
            var node = _knownOrder.Find(eventKey);
            if (node is not null) _knownOrder.Remove(node);
        }
    }

    private static long LoginNumber(string value) => long.TryParse(value, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0
        ? number : throw new InvalidOperationException("Protocol returned a non-canonical QQ number.");

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        _ingress.Writer.TryComplete();
        _outbox.Writer.TryComplete();
        await _pump.ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
