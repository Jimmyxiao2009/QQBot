using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Protocol.Media;
using QQBot.Protocol.Messaging;
using QQBot.Protocol.Network;
using QQBot.Protocol.Sync;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Services;

/// <summary>
/// PbSendMsg was acknowledged, but its server identity echo did not arrive before the bounded wait.
/// The message may have been sent; callers must reconcile and must not blind-retry it.
/// </summary>
public sealed class ProtocolMessageSendOutcomeUnknownException : InvalidOperationException
{
    public ProtocolMessageSendOutcomeUnknownException(MessageReceipt provisionalReceipt, Exception? inner = null)
        : base("QQ accepted PbSendMsg, but no matching realtime echo arrived. The message may have been sent; do not automatically resend.", inner)
        => ProvisionalReceipt = provisionalReceipt;

    public MessageReceipt ProvisionalReceipt { get; }
}

/// <summary>
/// Account-scoped classic QQ messaging facade. Requests are sent exactly once; reconnects and
/// application-level retries belong to the transport/account supervisor, never to this class.
/// </summary>
public sealed class ProtocolMessageService : IDisposable
{
    private const int MaximumCacheMessages = 500;
    private const int MaximumSeenKeys = 20_000;
    private const int MaximumBodyBytes = 16 * 1024 * 1024;
    private const string UploadedImagePrefix = "qq-image-v1:";
    private static readonly JsonSerializerOptions UploadJson = new()
    {
        PropertyNamingCaseInsensitive = true
    };

    private readonly ISsoTransport _transport;
    private readonly IQqCrypto _crypto;
    private readonly AccountId _accountId;
    private readonly Func<ChatMessage, Task> _eventSink;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly MessageTimeline _timeline = new();
    private readonly Dictionary<string, List<MessageEntry>> _history = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenOrder = new();
    private readonly List<InFlightSend> _inFlight = [];
    private readonly ConcurrentDictionary<string, UploadedImage> _uploads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _cryptoGate = new(1, 1);
    private readonly HighwayClient _highway;
    private ProtocolMessageParser _parser;
    private readonly SafeHttpDownloader _downloader;

    public ProtocolMessageService(
        ISsoTransport transport,
        IQqCrypto crypto,
        AccountId accountId,
        Func<ChatMessage, Task> eventSink,
        TimeProvider? timeProvider = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        _eventSink = eventSink ?? throw new ArgumentNullException(nameof(eventSink));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _highway = new HighwayClient(crypto, _timeProvider);
        _parser = new ProtocolMessageParser(transport.Uin)
        {
            Timeline = _timeline,
            HistoryResolver = key => SnapshotHistory(key)
        };
        var policy = new SafeHttpUriPolicy(
        [
            "qq.com", "qpic.cn", "qlogo.cn", "qqgdt.com", "qq.cn",
            "gchat.qpic.cn", "multimedia.nt.qq.com.cn", "c2cpicdw.qpic.cn",
            "gxh.vip.qq.com", "vip.qq.com"
        ]);
        _downloader = new SafeHttpDownloader(policy);
    }

    /// <summary>Observes successfully decoded pushes. Handlers must be idempotent.</summary>
    public event Func<string, byte[], bool, CancellationToken, Task>? PushIngested;

    public void Dispose() => _downloader.Dispose();

    /// <summary>Refreshes parser identity after session restore/login; safe before the first push.</summary>
    public void SetAuthenticatedUin(ulong uin)
    {
        if (uin == 0) throw new ArgumentOutOfRangeException(nameof(uin));
        Volatile.Write(ref _parser, new ProtocolMessageParser(uin)
        {
            Timeline = _timeline,
            HistoryResolver = key => SnapshotHistory(key)
        });
    }

    public async Task<MessageReceipt> SendAsync(
        ChatId chatId,
        IReadOnlyList<MessageSegment> segments,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chatId);
        ArgumentNullException.ThrowIfNull(segments);
        if (segments.Count == 0) throw new ArgumentException("At least one message segment is required.", nameof(segments));
        if (segments.Any(static segment => segment is null))
            throw new ArgumentException("Message segments cannot contain null entries.", nameof(segments));
        ct.ThrowIfCancellationRequested();

        // Validate the complete ordered message before any upload or network side effect.
        ReplySegment? reply = null;
        foreach (MessageSegment segment in segments)
        {
            switch (segment)
            {
                case TextSegment:
                case FaceSegment:
                    break;
                case AtSegment at:
                    if (!chatId.IsGroup)
                        throw new ProtocolCapabilityException(QQBotProtocolCapability.SendMessage,
                            "Classic QQ @ elements are only supported in group messages.");
                    if (!uint.TryParse(at.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
                        !string.Equals(at.TargetId, "all", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("At target must be a decimal QQ number or 'all'.", nameof(segments));
                    break;
                case ImageSegment:
                    break;
                case ReplySegment candidate:
                    if (reply is not null)
                        throw new ArgumentException("Only one reply element is supported.", nameof(segments));
                    reply = candidate;
                    break;
                default:
                    throw UnsupportedSegment(segment.Kind);
            }
        }

        MessageEntry? replySource = null;
        if (reply is not null)
        {
            replySource = FindByProtocolId(reply.ProtocolKey, reply.MessageId, chatId);
            if (replySource is null)
                throw new ProtocolCapabilityException(QQBotProtocolCapability.SendMessage,
                    "Reply requires a message already retrieved through this account service.");
        }

        EnsureConnected();
        ulong peer = ulong.Parse(chatId.PeerId, CultureInfo.InvariantCulture);
        var uploaded = new Dictionary<int, UploadedImage>();
        for (int index = 0; index < segments.Count; index++)
        {
            if (segments[index] is not ImageSegment image) continue;
            UploadedImage info = await ResolveOrUploadImageAsync(chatId, image.Media, null, ct).ConfigureAwait(false);
            uploaded[index] = info;
        }

        uint random = await NextRandomAsync().ConfigureAwait(false);
        uint seq = _transport.NextSequence();
        var rich = new PbWriter();
        rich.Bytes(1, attr => attr.Uint(3, random));
        if (replySource is not null)
            AppendReply(rich, chatId, peer, replySource, _transport.Uin);

        var plain = new StringBuilder();
        var projected = new List<MessageSegment>();
        for (int segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
        {
            MessageSegment segment = segments[segmentIndex];
            switch (segment)
            {
                case TextSegment text:
                    AppendTextParts(rich, text.Text);
                    plain.Append(text.Text);
                    projected.Add(text);
                    break;
                case FaceSegment faceSegment:
                    Face? face = ResolveFace(faceSegment.FaceId) ??
                        throw new ProtocolCapabilityException(QQBotProtocolCapability.SendMessage,
                            $"Face '{faceSegment.FaceId}' is not present in the verified upstream face table.");
                    FaceCodec.Append(rich, 2, face);
                    projected.Add(faceSegment);
                    break;
                case AtSegment at:
                    uint atUin = string.Equals(at.TargetId, "all", StringComparison.OrdinalIgnoreCase)
                        ? 0 : uint.Parse(at.TargetId, CultureInfo.InvariantCulture);
                    string label = at.DisplayName ?? (atUin == 0 ? "@全体成员" : "@" + at.TargetId);
                    if (string.IsNullOrEmpty(label))
                        throw new ArgumentException("At display name cannot be empty.", nameof(segments));
                    rich.Bytes(2, element => element.Bytes(1, text =>
                    {
                        text.String(1, label);
                        text.Bytes(3, BuildAttr6Buf(label.Length, atUin));
                    }));
                    projected.Add(at);
                    break;
                case ImageSegment image:
                    AppendImage(rich, chatId, uploaded[segmentIndex], image.IsSticker);
                    projected.Add(image);
                    break;
            }
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        var provisional = new ProtocolMessage
        {
            Id = "s-" + seq.ToString(CultureInfo.InvariantCulture) + "-" + random.ToString(CultureInfo.InvariantCulture),
            PeerId = chatId.PeerId,
            SenderId = _transport.Uin.ToString(CultureInfo.InvariantCulture),
            IsMine = true,
            InGroup = chatId.IsGroup,
            GroupId = chatId.IsGroup ? chatId.PeerId : null,
            Time = now,
            Text = plain.Length == 0 ? null : plain.ToString()
        };
        MessageEntry entry = CreateEntry(provisional, seq, random, 0, null, projected);
        var inflight = new InFlightSend
        {
            Entry = entry,
            Random = random,
            PlainText = plain.ToString(),
            Kind = projected.Any(segment => segment is ImageSegment) ? MessageKind.Image : MessageKind.Text,
            Time = now,
            EchoCompletion = new TaskCompletionSource<MessageEntry>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        lock (_gate)
        {
            Remember(entry);
            _inFlight.Add(inflight);
        }

        try
        {
            byte[] body = BuildSendMsgPacket(chatId, peer, rich.ToArray(), seq, random, (uint)now.ToUnixTimeSeconds());
            // Deliberately one attempt: a timed-out PbSendMsg may already have been accepted.
            SsoReply response = await _transport.SendRequestAsync("MessageSvc.PbSendMsg", body, 0, true, ct).ConfigureAwait(false);
            uint result = (uint)PbReader.GetUint(response.Body, 1, 0);
            if (result != 0)
            {
                string error = PbReader.GetString(response.Body, 2);
                throw new InvalidOperationException(string.IsNullOrEmpty(error)
                    ? "QQ message send failed (" + result.ToString(CultureInfo.InvariantCulture) + ")."
                    : error);
            }
            uint serverTime = (uint)PbReader.GetUint(response.Body, 3, 0);
            lock (_gate) entry.Message.Time = serverTime == 0 ? now : DateTimeOffset.FromUnixTimeSeconds(serverTime);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await inflight.EchoCompletion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception)
            {
                lock (_gate)
                {
                    var provisional = new MessageReceipt(_accountId, chatId, entry.Message.Id, entry.Message.Time)
                    {
                        ProtocolKey = entry.Key
                    };
                    throw new ProtocolMessageSendOutcomeUnknownException(provisional, exception);
                }
            }
            return new MessageReceipt(_accountId, chatId, entry.Message.Id, entry.Message.Time)
            {
                ProtocolKey = entry.Key
            };
        }
        finally
        {
            lock (_gate) _inFlight.Remove(inflight);
        }
    }

    public async Task RecallAsync(ProtocolMessageKey key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.AccountId != _accountId)
            throw new ArgumentException("Message key belongs to another account.", nameof(key));
        ct.ThrowIfCancellationRequested();
        EnsureConnected();
        MessageEntry? entry;
        lock (_gate) entry = FindEntry(key);
        if (entry is null)
        {
            ChatMessage? message = await GetMessageAsync(key, ct).ConfigureAwait(false);
            lock (_gate) entry = FindEntry(key);
            if (entry is null || message is null)
                throw new ProtocolCapabilityException(QQBotProtocolCapability.RecallMessage,
                    "The server did not return the sequence metadata required for recall.");
        }

        ulong peer = ulong.Parse(key.PeerId, CultureInfo.InvariantCulture);
        var request = new PbWriter();
        if (key.PeerKind == PeerKind.Group)
        {
            request.Bytes(2, group =>
            {
                group.Uint(1, 1);
                group.Uint(2, 0);
                group.Uint(3, peer);
                group.Bytes(4, item =>
                {
                    item.Uint(1, (ulong)key.Sequence);
                    item.Uint(2, (ulong)key.Random);
                    item.Uint(3, 0);
                });
                group.Bytes(5, new byte[] { 0x08, 0x00 });
            });
        }
        else
        {
            bool mine = entry.Message.SenderId == _transport.Uin.ToString(CultureInfo.InvariantCulture);
            ulong from = mine ? _transport.Uin : peer;
            ulong to = mine ? peer : _transport.Uin;
            ulong uid = entry.Uid != 0 ? entry.Uid : (0x0100000000000000UL | (ulong)key.Random);
            request.Bytes(1, conversation =>
            {
                conversation.Bytes(1, item =>
                {
                    item.Uint(1, from);
                    item.Uint(2, to);
                    item.Uint(3, (ulong)key.Sequence);
                    item.Uint(4, uid);
                    item.Uint(5, (ulong)key.UnixTimestampSeconds);
                    item.Uint(6, (ulong)key.Random);
                    item.Uint(7, 1);
                    item.Uint(8, 0);
                    item.Uint(9, 0);
                    item.Bytes(20, route => route.Bytes(1, c2c => c2c.Uint(1, to)));
                });
                conversation.Uint(2, 0);
                conversation.Bytes(3, new byte[] { 0x08, 0x00 });
                conversation.Uint(4, 1);
            });
        }
        SsoReply response = await _transport.SendRequestAsync("PbMessageSvc.PbMsgWithDraw", request.ToArray(), 0, true, ct).ConfigureAwait(false);
        byte[]? itemResponse = PbReader.GetBytes(response.Body, key.PeerKind == PeerKind.Group ? 2u : 1u);
        if (itemResponse is not null)
        {
            uint code = (uint)PbReader.GetUint(itemResponse, 1, 0);
            string error = PbReader.GetString(itemResponse, 2);
            if (code != 0 || (!string.IsNullOrEmpty(error) && !string.Equals(error, "Success", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(string.IsNullOrEmpty(error)
                    ? "QQ recall failed (" + code.ToString(CultureInfo.InvariantCulture) + ")."
                    : error);
        }
        lock (_gate)
        {
            entry.Message.Kind = MessageKind.System;
            entry.Message.Text = entry.Message.IsMine ? "你撤回了一条消息" : "你撤回了对方的一条消息";
            entry.Segments = [MessageSegment.Text(entry.Message.Text)];
        }
    }

    public async Task<Stream> DownloadAsync(MediaReference media, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (string.IsNullOrWhiteSpace(media.Url) || !Uri.TryCreate(media.Url, UriKind.Absolute, out Uri? uri))
            throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaDownload,
                "This media reference has no directly downloadable HTTP(S) URL.");
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaDownload,
                "Only HTTP(S) media URLs are supported.");
        int maximum = media.Size >= SafeHttpDownloaderMaximum
            ? SafeHttpDownloaderMaximum
            : (int)media.Size + 1;
        DownloadedMedia download = await _downloader.DownloadAsync(uri, maximum, ct).ConfigureAwait(false);
        if (media.Size > 0 && download.Bytes.LongLength != media.Size)
            throw new InvalidDataException("Downloaded media length does not match MediaReference.Size.");
        if (!string.IsNullOrEmpty(media.Sha256))
        {
            byte[] expected = Convert.FromHexString(media.Sha256);
            byte[] actual = SHA256.HashData(download.Bytes);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual))
                throw new InvalidDataException("Downloaded media SHA-256 does not match MediaReference.Sha256.");
        }
        return new MemoryStream(download.Bytes, writable: false);
    }

    private const int SafeHttpDownloaderMaximum = 128 * 1024 * 1024;

    public async Task<MediaReference> UploadAsync(
        ChatId chatId,
        MediaUploadRequest request,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chatId);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Content);
        if (!request.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaUpload,
                "Only the upstream-verified image upload flow is supported; generic file upload is not exposed.");
        ct.ThrowIfCancellationRequested();
        EnsureConnected();
        var loader = new ImageLoader(_crypto);
        LoadedImage image = await loader.LoadAsync(request.Content, ct).ConfigureAwait(false);
        UploadedImage uploaded = await UploadImageAsync(chatId, image, progress, ct).ConfigureAwait(false);
        string mediaId = UploadedImagePrefix + JsonSerializer.Serialize(uploaded, UploadJson);
        _uploads[mediaId] = uploaded;
        return new MediaReference(mediaId, request.FileName, request.ContentType,
            image.Bytes.LongLength, null, null);
    }

    public async Task IngestPushAsync(string command, byte[] body, bool compressed, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(body);
        ct.ThrowIfCancellationRequested();
        byte[] decoded = compressed ? Decompress(body, ct) : body;
        bool relevant = command is "OnlinePush.PbPushGroupMsg" or "OnlinePush.PbC2CMsgSync";
        if (relevant)
        {
            byte[]? message = PbReader.GetBytes(decoded, 1);
            if (message is not null)
                await IngestMessageAsync(message, command == "OnlinePush.PbPushGroupMsg", ct).ConfigureAwait(false);
        }
        Func<string, byte[], bool, CancellationToken, Task>? handler = PushIngested;
        if (handler is not null)
            await handler(command, decoded, false, ct).ConfigureAwait(false);
    }

    public async Task<MessagePage> GetHistoryAsync(
        ChatId chatId,
        string? cursor,
        int limit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chatId);
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        ct.ThrowIfCancellationRequested();
        EnsureConnected();
        ulong end;
        ulong random = 0;
        if (chatId.IsGroup)
        {
            if (string.IsNullOrEmpty(cursor))
                end = await GetGroupCurrentSequenceAsync(chatId, ct).ConfigureAwait(false);
            else if (!TryParseCursor(cursor, chatId, out end, out random))
                throw new ArgumentException("Group history cursor must be 'group:<endSequence>'.", nameof(cursor));
            if (end != 0) await FetchGroupHistoryAsync(chatId, end, limit, ct).ConfigureAwait(false);
        }
        else
        {
            if (string.IsNullOrEmpty(cursor))
            {
                end = (ulong)_timeProvider.GetUtcNow().ToUnixTimeSeconds();
                random = 0;
            }
            else if (!TryParseCursor(cursor, chatId, out end, out random))
                throw new ArgumentException("Private history cursor must be 'private:<time>:<random>'.", nameof(cursor));
            if (end != 0) await FetchPrivateHistoryAsync(chatId, end, random, limit, ct).ConfigureAwait(false);
        }

        List<MessageEntry> entries;
        lock (_gate) entries = SnapshotHistory(CacheKey(chatId)).ToList();
        List<MessageEntry> page = cursor is null
            ? entries.TakeLast(limit).ToList()
            : entries.Where(entry => chatId.IsGroup
                ? entry.Key.Sequence < end
                : entry.Key.UnixTimestampSeconds < end ||
                  (entry.Key.UnixTimestampSeconds == end && entry.Key.Random < random)).TakeLast(limit).ToList();
        string? next = null;
        if (page.Count > 0)
        {
            MessageEntry oldest = page[0];
            next = chatId.IsGroup
                ? "group:" + oldest.Key.Sequence.ToString(CultureInfo.InvariantCulture)
                : "private:" + oldest.Key.UnixTimestampSeconds.ToString(CultureInfo.InvariantCulture) + ":" +
                  oldest.Key.Random.ToString(CultureInfo.InvariantCulture);
        }
        return new MessagePage(_accountId, chatId)
        {
            Messages = page.Select(entry => Project(entry, DeliveryKind.Historical)).ToArray(),
            NextCursor = next
        };
    }

    public async Task<ChatMessage?> GetMessageAsync(ProtocolMessageKey key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.AccountId != _accountId)
            throw new ArgumentException("Message key belongs to another account.", nameof(key));
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            MessageEntry? cached = FindEntry(key);
            if (cached is not null) return Project(cached, DeliveryKind.Historical);
        }
        EnsureConnected();
        if (key.PeerKind == PeerKind.Group)
            await FetchGroupHistoryAsync(key.ChatId, (ulong)key.Sequence, 1, ct).ConfigureAwait(false);
        else
            await FetchPrivateHistoryAsync(key.ChatId, (ulong)key.UnixTimestampSeconds, (ulong)key.Random, 1, ct).ConfigureAwait(false);
        lock (_gate)
        {
            MessageEntry? entry = FindEntry(key);
            return entry is null ? null : Project(entry, DeliveryKind.Historical);
        }
    }

    public Task<IReadOnlyList<ChatMessage>> GetForwardedAsync(string forwardId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(forwardId);
        throw new ProtocolCapabilityException(QQBotProtocolCapability.GetForwardedMessages,
            "No upstream-verified forward-resource request was found in RealQQService.Send/History/Receive.");
    }

    private async Task IngestMessageAsync(byte[] bytes, bool forceGroup, CancellationToken ct)
    {
        if (!Volatile.Read(ref _parser).TryParse(bytes, forceGroup, out ProtocolMessage? message, out ProtocolChatTarget? target, out uint seq, out uint random))
            return;
        MessageEntry entry = CreateEntry(message!, seq, random, PbReader.GetUint(PbReader.GetBytes(bytes, 1), 7), null, null);
        bool emit;
        lock (_gate)
        {
            InFlightSend? inflight = message!.IsMine ? FindInFlightLocked(target!.Key, message, random) : null;
            if (inflight is not null)
            {
                inflight.Entry.Message.Time = message.Time;
                inflight.Entry.Message.Text ??= message.Text;
                lock (_gate)
                {
                    inflight.Entry.Key = entry.Key;
                    inflight.Entry.Message.Id = message!.Id;
                    inflight.Entry.Sequence = seq;
                    inflight.Entry.Random = random;
                    inflight.Entry.Uid = PbReader.GetUint(PbReader.GetBytes(bytes, 1), 7);
                    inflight.EchoCompletion.TrySetResult(inflight.Entry);
                    _timeline.Sequences[inflight.Entry.Message.Id] = seq;
                    if (random != 0) _timeline.Randoms[inflight.Entry.Message.Id] = random;
                }
                return;
            }
            emit = Remember(entry);
        }
        if (emit)
        {
            ChatMessage projected;
            lock (_gate) projected = Project(entry, DeliveryKind.Realtime);
            await _eventSink(projected).ConfigureAwait(false);
        }
    }

    private MessageEntry CreateEntry(ProtocolMessage message, uint seq, uint random, ulong uid,
        string? targetKey, IReadOnlyList<MessageSegment>? segments)
    {
        ChatId chat = ChatId.Create(message.InGroup ? PeerKind.Group : PeerKind.Private, message.PeerId);
        long timestamp = Math.Max(1, message.Time.ToUnixTimeSeconds());
        long stableRandom = random;
        if (stableRandom == 0)
        {
            // Some valid pushes omit attr.random. Derive it from stable wire identity, never process RNG.
            byte[] identity = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",
                _accountId.Value, chat.Value, message.Id, message.SenderId, timestamp)));
            stableRandom = Math.Abs(BitConverter.ToInt64(identity, 0)) % long.MaxValue + 1;
        }
        long stableSeq = seq == 0 ? 1 : seq;
        var key = new ProtocolMessageKey(_accountId, chat.Kind, chat.PeerId, stableSeq, stableRandom, timestamp);
        if (targetKey is null) targetKey = CacheKey(chat);
        return new MessageEntry(message, key, seq, random, uid, targetKey, segments);
    }

    private bool Remember(MessageEntry entry)
    {
        List<MessageEntry> list;
        if (!_history.TryGetValue(entry.TargetKey, out list))
        {
            list = [];
            _history[entry.TargetKey] = list;
        }
        MessageEntry? duplicate = list.FirstOrDefault(item =>
            item.Key.EventKey == entry.Key.EventKey || item.Message.Id == entry.Message.Id ||
            (entry.Message.InGroup && entry.Sequence != 0 && item.Sequence == entry.Sequence));
        if (duplicate is not null)
        {
            if (entry.Key.EventKey != duplicate.Key.EventKey && duplicate.Random == 0 && entry.Random != 0)
            {
                list.Remove(duplicate);
                list.Add(entry);
            }
            else
            {
                _timeline.Merge(list.Select(item => item.Message).ToList(), entry.Message, entry.Sequence, entry.Random,
                    (existing, incoming) => { });
                return false;
            }
        }
        else
        {
            list.Add(entry);
        }
        list.Sort((left, right) =>
        {
            int timeOrder = left.Message.Time.CompareTo(right.Message.Time);
            return timeOrder != 0 ? timeOrder : left.Sequence.CompareTo(right.Sequence);
        });
        _timeline.Insert(list.Select(item => item.Message).ToList(), entry.Message);
        _timeline.Sequences[entry.Message.Id] = entry.Sequence;
        if (entry.Random != 0) _timeline.Randoms[entry.Message.Id] = entry.Random;
        if (list.Count > MaximumCacheMessages) list.RemoveRange(0, list.Count - MaximumCacheMessages);
        if (_seen.Add(entry.Key.EventKey))
        {
            _seenOrder.Enqueue(entry.Key.EventKey);
            if (_seenOrder.Count > MaximumSeenKeys) _seen.Remove(_seenOrder.Dequeue());
        }
        return true;
    }

    private ChatMessage Project(MessageEntry entry, DeliveryKind delivery)
    {
        IReadOnlyList<MessageSegment> segments = entry.Segments ?? ProjectReceived(entry.Message);
        ChatMessage result = new(_accountId, entry.Key.ChatId, entry.Message.SenderId, entry.Message.Time)
        {
            SenderName = entry.Message.SenderName,
            IsMine = entry.Message.IsMine,
            MentionsMe = entry.Message.MentionsMe,
            ProtocolKey = entry.Key,
            DeliveryKind = delivery,
            Segments = segments
        };
        return result;
    }

    private static IReadOnlyList<MessageSegment> ProjectReceived(ProtocolMessage message)
    {
        var segments = new List<MessageSegment>();
        if (!string.IsNullOrEmpty(message.Text))
        {
            int start = 0;
            foreach (Faces.Part part in Faces.Split(message.Text))
            {
                // Reconstruct face elements using verified face IDs where possible.
                int index = message.Text.IndexOf(part.Face?.Token ?? part.Text ?? string.Empty, start, StringComparison.Ordinal);
                if (index < 0) continue;
                if (index > start) segments.Add(MessageSegment.Text(message.Text[start..index]));
                if (part.Face is not null) segments.Add(MessageSegment.Face(part.Face.Name));
                start = index + (part.Face?.Token.Length ?? part.Text?.Length ?? 0);
            }
            if (start < message.Text.Length) segments.Add(MessageSegment.Text(message.Text[start..]));
        }
        if (message.HasImage)
        {
            string url = message.ImageUri;
            AppendReceivedImage(segments, url, message.ImageMd5, message.FileName);
            if (message.ImageItems is { Count: > 1 })
                foreach (ProtocolMessageImage image in message.ImageItems.Skip(1))
                    AppendReceivedImage(segments, image.ImageUri, image.ImageMd5, message.FileName);
        }
        if (message.Kind == MessageKind.File && !string.IsNullOrEmpty(message.FileName))
        {
            segments.Add(MessageSegment.Text("[文件] " + message.FileName));
        }
        if (!string.IsNullOrEmpty(message.ReplyText)) segments.Add(MessageSegment.Text(message.ReplyText));
        if (segments.Count == 0) segments.Add(MessageSegment.Text(message.Preview));
        return segments;
    }

    private static void AppendReceivedImage(
        List<MessageSegment> segments, string url, byte[]? md5, string? fileName)
    {
        segments.Add(MessageSegment.Image(new MediaReference(
            md5 is { Length: 16 } ? Convert.ToHexStringLower(md5) : url,
            string.IsNullOrEmpty(fileName) ? "image" : fileName,
            "image/*", 0, Uri.IsWellFormedUriString(url, UriKind.Absolute) ? url : null, null)));
    }

    private MessageEntry? FindByProtocolId(ProtocolMessageKey? key, string messageId, ChatId chat)
    {
        lock (_gate)
        {
            if (key is not null) return FindEntry(key);
            if (!_history.TryGetValue(CacheKey(chat), out List<MessageEntry>? list)) return null;
            return list.FirstOrDefault(entry => entry.Message.Id == messageId);
        }
    }

    private MessageEntry? FindEntry(ProtocolMessageKey key)
    {
        if (!_history.TryGetValue(CacheKey(key.ChatId), out List<MessageEntry>? list)) return null;
        return list.FirstOrDefault(entry => entry.Key.EventKey == key.EventKey);
    }

    private IReadOnlyList<ProtocolMessage> SnapshotHistory(string key)
    {
        lock (_gate)
            return _history.TryGetValue(key, out List<MessageEntry>? list)
                ? list.Select(entry => entry.Message).ToArray()
                : [];
    }

    private InFlightSend? FindInFlightLocked(string key, ProtocolMessage message, uint random)
    {
        foreach (InFlightSend candidate in _inFlight)
        {
            if (candidate.Entry.TargetKey != key) continue;
            if (random != 0 && candidate.Random == random) return candidate;
            if (random != 0 && candidate.Random != 0) continue;
            if (Math.Abs((candidate.Time - message.Time).TotalSeconds) >= 60) continue;
            if (candidate.Kind == MessageKind.Image && message.Kind is MessageKind.Image or MessageKind.Text) return candidate;
            if (candidate.Kind == MessageKind.Text && Normalize(candidate.PlainText) == Normalize(message.Text)) return candidate;
        }
        return null;
    }

    private static string Normalize(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Trim();

    private void EnsureConnected()
    {
        if (!_transport.IsConnected || !_transport.Authenticated || _transport.Uin == 0)
            throw new InvalidOperationException("An authenticated, connected SSO transport is required.");
    }

    private async Task<uint> NextRandomAsync()
    {
        // NativeQqCrypto owns process-global RNG; serialize all direct calls made by this service.
        await _cryptoGate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[] bytes = _crypto.RandomBytes(4);
            uint value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
            return value == 0 ? 1 : value;
        }
        finally { _cryptoGate.Release(); }
    }

    private async Task<byte[]> RandomBytesSerializedAsync(int count)
    {
        await _cryptoGate.WaitAsync().ConfigureAwait(false);
        try { return _crypto.RandomBytes(count); }
        finally { _cryptoGate.Release(); }
    }

    private static Face? ResolveFace(string value) =>
        Faces.Find(value) ?? (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            ? Faces.FindById(id)
            : null);

    private static void AppendTextParts(PbWriter rich, string text)
    {
        foreach (Faces.Part part in Faces.Split(text))
        {
            if (part.Face is not null) FaceCodec.Append(rich, 2, part.Face);
            else if (!string.IsNullOrEmpty(part.Text))
                rich.Bytes(2, element => element.Bytes(1, item => item.String(1, part.Text)));
        }
    }

    private static byte[] BuildAttr6Buf(int charLength, uint uin)
    {
        byte[] bytes = new byte[13];
        bytes[1] = 1;
        bytes[4] = (byte)(charLength >> 8);
        bytes[5] = (byte)charLength;
        bytes[6] = uin == 0 ? (byte)1 : (byte)0;
        bytes[7] = (byte)(uin >> 24);
        bytes[8] = (byte)(uin >> 16);
        bytes[9] = (byte)(uin >> 8);
        bytes[10] = (byte)uin;
        return bytes;
    }

    private static void AppendReply(PbWriter rich, ChatId chat, ulong peer, MessageEntry source, ulong selfUin)
    {
        if (source.Sequence == 0) return;
        ulong sender = ulong.TryParse(source.Message.SenderId, out ulong value) ? value : 0;
        ulong to = chat.IsGroup ? peer : (source.Message.IsMine ? peer : selfUin);
        rich.Bytes(2, element => element.Bytes(45, reply =>
        {
            reply.Uint(1, source.Sequence);
            reply.Uint(2, sender);
            reply.Uint(3, (ulong)Math.Max(0, source.Message.Time.ToUnixTimeSeconds()));
            reply.Uint(4, 1);
            string quote = source.Message.HasText ? source.Message.Text :
                source.Message.HasImage ? "[图片]" : Faces.ToPlain(source.Message.Preview);
            foreach (Faces.Part part in Faces.Split(quote))
            {
                if (part.Face is not null) FaceCodec.Append(reply, 5, part.Face);
                else if (!string.IsNullOrEmpty(part.Text))
                    reply.Bytes(5, element => element.Bytes(1, text => text.String(1, part.Text)));
            }
            reply.Uint(6, 0);
            reply.Bytes(7, []);
            reply.Bytes(8, reserved =>
            {
                if (source.Uid != 0) reserved.Uint(3, source.Uid);
                if (source.Random != 0) reserved.Uint(6, source.Random);
                if (!chat.IsGroup) reserved.Uint(8, source.Sequence);
            });
            reply.Bytes(9, []);
            if (to != 0) reply.Uint(10, to);
            reply.Bytes(11, []);
        }));
    }

    private void AppendImage(PbWriter rich, ChatId chat, UploadedImage image, bool sticker)
    {
        if (chat.IsGroup)
        {
            rich.Bytes(2, element => element.Bytes(8, customFace =>
            {
                customFace.String(2, ImageResourceId(image.Md5, image.Extension));
                customFace.Bytes(5, new byte[4]);
                customFace.Uint(7, image.FileId);
                customFace.Uint(10, 66);
                customFace.Uint(12, 1);
                customFace.Bytes(13, image.Md5);
                customFace.Uint(17, 5);
                customFace.Uint(20, image.ImageType);
                customFace.Uint(22, image.Width);
                customFace.Uint(23, image.Height);
                customFace.Uint(25, (ulong)image.Size);
                if (sticker) customFace.Bytes(34, reserved => reserved.Uint(1, 1));
            }));
        }
        else
        {
            rich.Bytes(2, element => element.Bytes(4, imageElement =>
            {
                imageElement.String(1, image.Resource);
                imageElement.Uint(2, (ulong)image.Size);
                imageElement.String(3, image.Resource);
                imageElement.Uint(5, image.ImageType);
                imageElement.Bytes(7, image.Md5);
                imageElement.Uint(8, image.Height);
                imageElement.Uint(9, image.Width);
                imageElement.String(10, image.Resource);
                imageElement.Uint(16, 0);
                imageElement.Uint(24, (ulong)image.Size);
                imageElement.Uint(25, (ulong)image.Size);
                if (sticker) imageElement.Bytes(29, reserved => reserved.Uint(1, 1));
            }));
        }
    }

    private async Task<UploadedImage> ResolveOrUploadImageAsync(
        ChatId chat, MediaReference media, IProgress<double>? progress, CancellationToken ct)
    {
        if (media.MediaId.StartsWith(UploadedImagePrefix, StringComparison.Ordinal))
        {
            UploadedImage? image;
            if (_uploads.TryGetValue(media.MediaId, out image)) return CheckUploadChat(chat, image);
            try
            {
                image = JsonSerializer.Deserialize<UploadedImage>(media.MediaId[UploadedImagePrefix.Length..], UploadJson);
            }
            catch (JsonException)
            {
                throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaUpload,
                    "Uploaded image token is invalid; upload the source image again.");
            }
            if (image is null || image.Md5 is not { Length: 16 } || string.IsNullOrEmpty(image.Resource))
                throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaUpload, "Uploaded image token is incomplete.");
            _uploads[media.MediaId] = image;
            return CheckUploadChat(chat, image);
        }
        if (string.IsNullOrWhiteSpace(media.Url) || !Uri.TryCreate(media.Url, UriKind.Absolute, out Uri? uri))
            throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaUpload,
                "Image send requires MediaReference.Url or an image token returned by UploadAsync.");
        var loader = new ImageLoader(_crypto);
        LoadedImage loaded = await loader.LoadAsync(uri, _downloader, ct).ConfigureAwait(false);
        return await UploadImageAsync(chat, loaded, progress, ct).ConfigureAwait(false);
    }

    private static UploadedImage CheckUploadChat(ChatId chat, UploadedImage image)
    {
        if (image.ChatId != chat.Value)
            throw new ProtocolCapabilityException(QQBotProtocolCapability.MediaUpload,
                "An uploaded image token is bound to its destination chat; upload again for this chat.");
        return image;
    }

    private async Task<UploadedImage> UploadImageAsync(
        ChatId chat, LoadedImage image, IProgress<double>? progress, CancellationToken ct)
    {
        EnsureConnected();
        if (chat.IsGroup) return await UploadGroupImageAsync(chat, image, progress, ct).ConfigureAwait(false);
        return await UploadFriendImageAsync(chat, image, progress, ct).ConfigureAwait(false);
    }

    private async Task<UploadedImage> UploadGroupImageAsync(
        ChatId chat, LoadedImage image, IProgress<double>? progress, CancellationToken ct)
    {
        ulong group = ulong.Parse(chat.PeerId, CultureInfo.InvariantCulture);
        string name = Convert.ToHexStringLower(await RandomBytesSerializedAsync(8).ConfigureAwait(false)) + image.Extension;
        var request = new PbWriter();
        request.Uint(1, 3);
        request.Uint(2, 1);
        request.Bytes(3, upload =>
        {
            upload.Uint(1, group);
            upload.Uint(2, _transport.Uin);
            upload.Bytes(4, image.Md5);
            upload.Uint(5, (ulong)image.Bytes.LongLength);
            upload.String(6, name);
            upload.Uint(7, 5);
            upload.Uint(8, 9);
            upload.Uint(9, 1);
            upload.Uint(10, image.Width ?? 0);
            upload.Uint(11, image.Height ?? 0);
            upload.Uint(12, image.ImageType);
            upload.String(13, "8.2.7.4410");
            upload.Uint(15, 1006);
            upload.Bytes(17, []);
            upload.Bytes(20, []);
        });
        request.Bytes(1001, []);
        SsoReply response = await _transport.SendRequestAsync("ImgStore.GroupPicUp", request.ToArray(), 0, false, ct).ConfigureAwait(false);
        byte[]? result = PbReader.GetBytes(response.Body, 3);
        if (result is null) throw new InvalidDataException("ImgStore.GroupPicUp returned no upload result.");
        uint code = (uint)PbReader.GetUint(result, 2, 0);
        if (code != 0) throw new InvalidOperationException(FirstError(PbReader.GetString(result, 3), "Group image apply upload failed (" + code + ")."));
        ulong fileId = PbReader.GetUint(result, 9, 0);
        if (fileId == 0) fileId = PbReader.GetUint(result, 1, 0);
        if (PbReader.GetUint(result, 4, 0) == 0)
        {
            var ips = new List<uint>();
            var ports = new List<uint>();
            ReadRepeatedUints(result, 6, ips);
            ReadRepeatedUints(result, 7, ports);
            using var content = new MemoryStream(image.Bytes, writable: false);
            await _highway.UploadAsync(content, image.Bytes.LongLength, _transport.Uin, 2, image.Md5,
                PbReader.GetBytes(result, 8) ?? [], HighwayClient.BuildEndpoints(ips, ports), ct, progress).ConfigureAwait(false);
        }
        else progress?.Report(1);
        return new UploadedImage
        {
            ChatId = chat.Value,
            Resource = ImageResourceId(image.Md5, image.Extension),
            Md5 = image.Md5,
            FileId = fileId,
            Width = image.Width ?? 0,
            Height = image.Height ?? 0,
            ImageType = image.ImageType,
            Extension = image.Extension,
            Size = image.Bytes.LongLength
        };
    }

    private async Task<UploadedImage> UploadFriendImageAsync(
        ChatId chat, LoadedImage image, IProgress<double>? progress, CancellationToken ct)
    {
        ulong peer = ulong.Parse(chat.PeerId, CultureInfo.InvariantCulture);
        string name = Convert.ToHexStringLower(await RandomBytesSerializedAsync(8).ConfigureAwait(false)) + image.Extension;
        var request = new PbWriter();
        request.Uint(1, 1);
        request.Bytes(2, upload =>
        {
            upload.Uint(1, _transport.Uin);
            upload.Uint(2, peer);
            upload.Bytes(4, image.Md5);
            upload.Uint(5, (ulong)image.Bytes.LongLength);
            upload.String(6, name);
            upload.Uint(7, 5);
            upload.Uint(8, 9);
            upload.Uint(12, 1);
            upload.Uint(13, 1);
            upload.Uint(14, image.Width ?? 0);
            upload.Uint(15, image.Height ?? 0);
            upload.Uint(16, image.ImageType);
            upload.String(17, "8.2.7.4410");
            upload.Bytes(18, []);
            upload.Uint(22, 1);
            upload.Bytes(23, []);
        });
        request.Uint(10, 3);
        SsoReply response = await _transport.SendRequestAsync("LongConn.OffPicUp", request.ToArray(), 0, false, ct).ConfigureAwait(false);
        string topError = PbReader.GetString(response.Body, 10);
        if (!string.IsNullOrEmpty(topError)) throw new InvalidOperationException(topError);
        byte[]? result = PbReader.GetBytes(response.Body, 2);
        if (result is null) throw new InvalidDataException("LongConn.OffPicUp returned no upload result.");
        uint code = (uint)PbReader.GetUint(result, 3, 0);
        if (code != 0) throw new InvalidOperationException(FirstError(PbReader.GetString(result, 4), "Friend image apply upload failed (" + code + ")."));
        string resource = PbReader.GetString(result, 10);
        if (string.IsNullOrEmpty(resource)) throw new InvalidDataException("Friend image upload returned an empty resource id.");
        if (PbReader.GetUint(result, 5, 0) == 0)
        {
            var ips = new List<uint>();
            var ports = new List<uint>();
            ReadRepeatedUints(result, 7, ips);
            ReadRepeatedUints(result, 8, ports);
            using var content = new MemoryStream(image.Bytes, writable: false);
            await _highway.UploadAsync(content, image.Bytes.LongLength, _transport.Uin, 1, image.Md5,
                PbReader.GetBytes(result, 9) ?? [], HighwayClient.BuildEndpoints(ips, ports), ct, progress).ConfigureAwait(false);
        }
        else progress?.Report(1);
        return new UploadedImage
        {
            ChatId = chat.Value,
            Resource = resource,
            Md5 = image.Md5,
            Width = image.Width ?? 0,
            Height = image.Height ?? 0,
            ImageType = image.ImageType,
            Extension = image.Extension,
            Size = image.Bytes.LongLength
        };
    }

    private async Task<ulong> GetGroupCurrentSequenceAsync(ChatId chat, CancellationToken ct)
    {
        ulong group = ulong.Parse(chat.PeerId, CultureInfo.InvariantCulture);
        var request = new PbWriter();
        request.Uint(1, 16);
        request.Bytes(2, info =>
        {
            info.Uint(1, group);
            info.Bytes(2, mask =>
            {
                mask.Uint(6, 0);
                mask.Bytes(15, []);
                mask.Uint(22, 0);
                mask.Uint(23, 0);
                mask.Uint(53, 0);
            });
        });
        request.Uint(3, 0);
        byte[] body = await OidbSendAsync(0x88d, 0, request.ToArray(), ct).ConfigureAwait(false);
        var reader = new PbReader(body);
        PbField field;
        while (reader.Next(out field))
        {
            if (field.Tag != 1 || field.WireType != 2 || PbReader.GetUint(field.BytesValue, 1) != group ||
                PbReader.GetUint(field.BytesValue, 2, 0) != 0) continue;
            byte[]? info = PbReader.GetBytes(field.BytesValue, 3);
            if (info is not null) return PbReader.GetUint(info, 22, 0);
        }
        return 0;
    }

    private async Task FetchGroupHistoryAsync(ChatId chat, ulong end, int count, CancellationToken ct)
    {
        ulong group = ulong.Parse(chat.PeerId, CultureInfo.InvariantCulture);
        ulong span = (ulong)Math.Max(1, count - 1);
        ulong begin = end > span ? end - span : 1;
        var request = new PbWriter();
        request.Uint(1, group);
        request.Uint(2, begin);
        request.Uint(3, end);
        request.Uint(6, 0);
        SsoReply response = await _transport.SendRequestAsync("MessageSvc.PbGetGroupMsg", request.ToArray(), 0, false, ct).ConfigureAwait(false);
        uint result = (uint)PbReader.GetUint(response.Body, 1, 0);
        if (result != 0) throw new InvalidOperationException("Group history request failed (" + result + ").");
        var reader = new PbReader(response.Body);
        PbField field;
        while (reader.Next(out field))
        {
            if (field.Tag != 6 || field.WireType != 2 || !Volatile.Read(ref _parser).TryParse(field.BytesValue, true,
                    out ProtocolMessage? message, out ProtocolChatTarget? target, out uint seq, out uint random) ||
                target!.Key != CacheKey(chat)) continue;
            MessageEntry entry = CreateEntry(message!, seq, random, PbReader.GetUint(PbReader.GetBytes(field.BytesValue, 1), 7), null, null);
            lock (_gate) Remember(entry);
        }
    }

    private async Task FetchPrivateHistoryAsync(ChatId chat, ulong time, ulong random, int count, CancellationToken ct)
    {
        ulong peer = ulong.Parse(chat.PeerId, CultureInfo.InvariantCulture);
        var request = new PbWriter();
        request.Uint(1, peer);
        request.Uint(2, time);
        request.Uint(3, random);
        request.Uint(4, (uint)Math.Max(1, count));
        SsoReply response = await _transport.SendRequestAsync("MessageSvc.PbGetOneDayRoamMsg", request.ToArray(), 0, false, ct).ConfigureAwait(false);
        uint result = (uint)PbReader.GetUint(response.Body, 1, 0);
        if (result != 0) throw new InvalidOperationException("Private roam history request failed (" + result + ").");
        var reader = new PbReader(response.Body);
        PbField field;
        while (reader.Next(out field))
        {
            if (field.Tag != 6 || field.WireType != 2 || !Volatile.Read(ref _parser).TryParse(field.BytesValue, false,
                    out ProtocolMessage? message, out ProtocolChatTarget? target, out uint seq, out uint msgRandom) ||
                target!.Key != CacheKey(chat)) continue;
            MessageEntry entry = CreateEntry(message!, seq, msgRandom, PbReader.GetUint(PbReader.GetBytes(field.BytesValue, 1), 7), null, null);
            lock (_gate) Remember(entry);
        }
    }

    private async Task<byte[]> OidbSendAsync(uint command, uint service, byte[] body, CancellationToken ct)
    {
        var packet = new PbWriter();
        packet.Uint(1, command);
        packet.Uint(2, service);
        packet.Bytes(4, body);
        packet.String(6, "Android " + QqProfile.Version);
        string name = string.Format(CultureInfo.InvariantCulture, "OidbSvc.0x{0:x}_{1}", command, service);
        SsoReply response = await _transport.SendRequestAsync(name, packet.ToArray(), 0, false, ct).ConfigureAwait(false);
        uint result = (uint)PbReader.GetUint(response.Body, 3, 0);
        if (result != 0)
            throw new InvalidOperationException(FirstError(PbReader.GetString(response.Body, 5), name + " failed (" + result + ")."));
        return PbReader.GetBytes(response.Body, 4) ?? [];
    }

    private static bool TryParseCursor(string cursor, ChatId chat, out ulong value, out ulong random)
    {
        value = 0;
        random = 0;
        string prefix = chat.IsGroup ? "group:" : "private:";
        if (!cursor.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string[] parts = cursor[prefix.Length..].Split(':');
        if ((chat.IsGroup && parts.Length != 1) || (!chat.IsGroup && parts.Length is < 1 or > 2)) return false;
        if (!ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out value) || value == 0) return false;
        if (parts.Length == 2 && !ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out random)) return false;
        return true;
    }

    private static byte[] BuildSendMsgPacket(ChatId chat, ulong peer, byte[] rich, uint seq, uint random, uint now)
    {
        var body = new PbWriter();
        body.Bytes(1, route => route.Bytes(chat.IsGroup ? 2u : 1u, destination => destination.Uint(1, peer)));
        body.Bytes(2, content =>
        {
            content.Uint(1, 1);
            content.Uint(2, 0);
            content.Uint(3, 0);
        });
        body.Bytes(3, message => message.Bytes(1, rich));
        body.Uint(4, seq);
        body.Uint(5, random);
        body.Bytes(6, chat.IsGroup ? [] : MakeSyncCookie(now));
        if (chat.IsGroup) body.Uint(8, 1);
        return body.ToArray();
    }

    private static byte[] MakeSyncCookie(uint now)
    {
        var writer = new PbWriter();
        writer.Uint(2, now);
        writer.Uint(3, 758330138);
        writer.Uint(4, 2480149246u);
        writer.Uint(5, 1167238020);
        writer.Uint(11, 3913056418u);
        writer.Uint(12, 0x1d);
        return writer.ToArray();
    }

    private static string ImageResourceId(byte[] md5, string extension)
    {
        string hex = Convert.ToHexString(md5);
        string ext = string.IsNullOrEmpty(extension) ? ".PNG" : extension.ToUpperInvariant();
        return "{" + hex[..8] + "-" + hex.Substring(8, 4) + "-" + hex.Substring(12, 4) + "-" +
            hex.Substring(16, 4) + "-" + hex.Substring(20, 12) + "}" + ext;
    }

    private static void ReadRepeatedUints(byte[] bytes, uint tag, List<uint> values)
    {
        var reader = new PbReader(bytes);
        PbField field;
        while (reader.Next(out field))
            if (field.Tag == tag && field.WireType == 0) values.Add((uint)field.UintValue);
    }

    private static byte[] Decompress(byte[] bytes, CancellationToken ct)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (output.Length + read > MaximumBodyBytes) throw new InvalidDataException("Decompressed push exceeds the size limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string FirstError(string? preferred, string fallback) => string.IsNullOrEmpty(preferred) ? fallback : preferred;

    private static string CacheKey(ChatId chat) => (chat.IsGroup ? "g:" : "f:") + chat.PeerId;

    private static ProtocolCapabilityException UnsupportedSegment(MessageSegmentKind kind) =>
        new(QQBotProtocolCapability.SendMessage,
            $"Message segment '{kind}' has no verified classic QQ send payload; it was not silently dropped.");

    private sealed class MessageEntry
    {
        public required ProtocolMessage Message { get; init; }
        public required ProtocolMessageKey Key { get; set; }
        public required string TargetKey { get; init; }
        public uint Sequence { get; set; }
        public uint Random { get; set; }
        public ulong Uid { get; set; }
        public IReadOnlyList<MessageSegment>? Segments { get; set; }
    }

    private sealed class InFlightSend
    {
        public required MessageEntry Entry { get; init; }
        public required uint Random { get; init; }
        public required string PlainText { get; init; }
        public required MessageKind Kind { get; init; }
        public required DateTimeOffset Time { get; init; }
        public required TaskCompletionSource<MessageEntry> EchoCompletion { get; init; }
    }

    private sealed class UploadedImage
    {
        public UploadedImage() { }
        public string ChatId { get; set; } = string.Empty;
        public string Resource { get; set; } = string.Empty;
        public byte[] Md5 { get; set; } = [];
        public ulong FileId { get; set; }
        public uint Width { get; set; }
        public uint Height { get; set; }
        public uint ImageType { get; set; }
        public string Extension { get; set; } = string.Empty;
        public long Size { get; set; }
    }

}
