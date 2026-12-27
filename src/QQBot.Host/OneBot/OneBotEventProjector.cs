using System.Text.Json;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.Storage;
using QQBot.Host.Events;
using QQBot.Host.Resources;
using QQBot.OneBot;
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
    private const int MaxProjectionRetries = 2;
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    private readonly IQQProtocol _protocol;
    private readonly AccountId _accountId;
    private readonly QQBotOneBotApiHandler _api;
    private readonly Channel<BotEvent> _ingress;
    private readonly Channel<JsonElement> _outbox;
    private readonly object _sync = new();
    private readonly LinkedList<string> _knownOrder = new();
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _retryAttempts = new(StringComparer.Ordinal);
    private readonly int _deduplicationWindow;
    private readonly Action<Exception> _onError;
    private readonly CancellationTokenSource _lifetime = new();
    private int _pumpStarted;
    private int _disposed;
    private Task _pump = Task.CompletedTask;
    private Task _heartbeatPump = Task.CompletedTask;
    private long _selfId;
    private int _lastOnline = -1;

    public OneBotEventProjector(IQQProtocol protocol, AccountId accountId, MessageIdStore messageIds,
        SafeResourceLoader resources, int capacity = 1024, int deduplicationWindow = DefaultDeduplicationWindow)
        : this(protocol, accountId, messageIds, resources, capacity, deduplicationWindow, null)
    {
    }

    public OneBotEventProjector(IQQProtocol protocol, AccountId accountId, MessageIdStore messageIds,
        SafeResourceLoader resources, int capacity, int deduplicationWindow, Action<Exception>? onError)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        _protocol = protocol;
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
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        _outbox = Channel.CreateBounded<JsonElement>(new BoundedChannelOptions(capacity)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        _heartbeatPump = PumpHeartbeatAsync(_lifetime.Token);
    }

    public ChannelReader<JsonElement> Events => _outbox.Reader;
    public long DroppedIngress => _droppedIngress;
    public long DroppedOutbox => _droppedOutbox;
    public long ProjectionErrors => _projectionErrors;
    public long RetriedEvents => _retriedEvents;
    public long RetryDrops => _retryDrops;
    public long RetryEnqueueDrops => _retryEnqueueDrops;
    private long _droppedIngress;
    private long _droppedOutbox;
    private long _projectionErrors;
    private long _retriedEvents;
    private long _retryDrops;
    private long _retryEnqueueDrops;

    /// <summary>Nonblocking ingress for supervisor callbacks; duplicates and overflow are discarded.</summary>
    public bool TryPublish(BotEvent botEvent)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(botEvent);
        if (botEvent.AccountId != _accountId || botEvent.DeliveryKind != DeliveryKind.Realtime) return false;
        if (botEvent is not (MessageBotEvent or NoticeBotEvent { NoticeKind: BotNoticeKind.FriendRequest })) return false;
        if (!_ingress.Writer.TryWrite(botEvent))
        {
            if (!_ingress.Reader.TryRead(out _)) return false;
            Interlocked.Increment(ref _droppedIngress);
            if (!_ingress.Writer.TryWrite(botEvent)) return false;
        }
        EnsurePump();
        return true;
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

    private async Task ProjectAndPublishAsync(BotEvent botEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (botEvent.AccountId != _accountId || botEvent.DeliveryKind != DeliveryKind.Realtime) return;
        var identity = botEvent.GetType().Name + ":" + botEvent.EventKey;
        if (!TryRemember(identity)) return;
        try
        {
            var projected = await ProjectAsync(botEvent, cancellationToken).ConfigureAwait(false);
            if (projected is null) { Forget(identity); ClearRetry(identity); return; }
            var payload = OneBotEventSerializer.Serialize(projected);
            TryPublishOutbox(payload);
            ClearRetry(identity);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _projectionErrors);
            if (TryAcquireRetry(identity, exception))
            {
                Forget(identity);
                Interlocked.Increment(ref _retriedEvents);
                if (_ingress.Writer.TryWrite(botEvent))
                {
                    ReportError(exception);
                    return;
                }
                Interlocked.Increment(ref _retryEnqueueDrops);
                TryRemember(identity);
            }
            if (IsTransient(exception)) Interlocked.Increment(ref _retryDrops);
            ClearRetry(identity);
            ReportError(exception);
        }
    }

    private void ReportError(Exception exception)
    {
        try { _onError(exception); }
        catch (Exception) { Interlocked.Increment(ref _projectionErrors); }
    }

    private async Task PumpHeartbeatAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (Volatile.Read(ref _selfId) == 0)
                {
                    if (_protocol.State != QQBot.Core.State.AccountState.Online) continue;
                    try
                    {
                        var login = await _api.GetLoginInfoAsync(cancellationToken).ConfigureAwait(false);
                        if (login is null || !login.Value.TryGetProperty("user_id", out var userId) ||
                            !userId.TryGetInt64(out var id) || id <= 0) continue;
                        Interlocked.Exchange(ref _selfId, id);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        ReportError(exception);
                        continue;
                    }
                }
                var online = _protocol.State == QQBot.Core.State.AccountState.Online;
                var onlineFlag = online ? 1 : 0;
                if (Interlocked.Exchange(ref _lastOnline, onlineFlag) != onlineFlag)
                {
                    TryPublishOutbox(OneBotEventSerializer.Serialize(new OneBotMetaEvent
                    {
                        SelfId = Interlocked.Read(ref _selfId),
                        Time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        PostType = "meta_event",
                        MetaEventType = "lifecycle",
                        SubType = online ? "connect" : "disconnect"
                    }));
                }
                var heartbeat = new OneBotMetaEvent
                {
                    SelfId = Interlocked.Read(ref _selfId),
                    Time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    PostType = "meta_event",
                    MetaEventType = "heartbeat",
                    Online = online,
                    Good = online,
                    Interval = (long)HeartbeatInterval.TotalMilliseconds
                };
                TryPublishOutbox(OneBotEventSerializer.Serialize(heartbeat));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void TryPublishOutbox(JsonElement payload)
    {
        if (_outbox.Writer.TryWrite(payload)) return;
        _outbox.Reader.TryRead(out _);
        Interlocked.Increment(ref _droppedOutbox);
        _outbox.Writer.TryWrite(payload);
    }

    private bool TryAcquireRetry(string identity, Exception exception)
    {
        if (!IsTransient(exception)) return false;
        lock (_sync)
        {
            if (!_retryAttempts.ContainsKey(identity) && _retryAttempts.Count >= _deduplicationWindow) return false;
            var attempts = _retryAttempts.GetValueOrDefault(identity);
            if (attempts >= MaxProjectionRetries) return false;
            _retryAttempts[identity] = attempts + 1;
            return true;
        }
    }

    private void ClearRetry(string identity)
    {
        lock (_sync) _retryAttempts.Remove(identity);
    }

    private static bool IsTransient(Exception exception) => exception switch
    {
        MessageIdStoreDatabaseException => true,
        HttpRequestException => true,
        IOException => true,
        TimeoutException => true,
        OperationCanceledException => true,
        System.Net.Sockets.SocketException => true,
        OneBotOperationException { Retcode: OneBotRetCodes.OperationFailed } => true,
        _ => false
    };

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
                    SelfId = LoginNumber(profile.Uin),
                    Time = message.SentAt.ToUnixTimeSeconds(),
                    PostType = "message",
                    MessageType = message.ChatId.IsGroup ? "group" : "private",
                    SubType = message.ChatId.IsGroup ? "normal" : "other",
                    MessageId = messageId,
                    UserId = message.IsMine ? LoginNumber(profile.Uin) : LoginNumber(message.SenderId),
                    GroupId = message.ChatId.IsGroup ? LoginNumber(message.ChatId.PeerId) : null,
                    Message = CqCodec.ToJsonElement(segments),
                    RawMessage = CqCodec.Serialize(segments),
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
            SelfId = LoginNumber(profile.Uin),
            Time = notice.OccurredAt.ToUnixTimeSeconds(),
            PostType = "request",
            RequestType = "friend",
            SubType = null,
            UserId = LoginNumber(request.Uin),
            Comment = request.Message,
            Flag = request.RequestId,
            QuickOperations = new OneBotQuickOperations { Approve = true }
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
        await _heartbeatPump.ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
