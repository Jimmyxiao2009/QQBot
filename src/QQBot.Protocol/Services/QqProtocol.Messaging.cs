using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Protocol.Network;
using QQBot.Protocol.Services;

namespace QQBot.Protocol;

public sealed partial class QqProtocol
{
    public Task<MessagePage> GetMessageHistoryAsync(ChatId chatId, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chatId);
        if (limit is <= 0 or > 100) throw new ArgumentOutOfRangeException(nameof(limit), "History page size must be between 1 and 100.");
        EnsureOnline();
        return RequiredMessages().GetHistoryAsync(chatId, cursor, limit, cancellationToken);
    }

    public Task<ChatMessage?> GetMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.AccountId != _accountId) throw new ArgumentException("Message key belongs to another account.", nameof(key));
        EnsureOnline();
        return RequiredMessages().GetMessageAsync(key, cancellationToken);
    }

    public Task<IReadOnlyList<ChatMessage>> GetForwardedMessagesAsync(string forwardId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(forwardId)) throw new ArgumentException("Forward identifier is required.", nameof(forwardId));
        EnsureOnline();
        return RequiredMessages().GetForwardedAsync(forwardId, cancellationToken);
    }

    public Task<Stream> DownloadMediaAsync(MediaReference media, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        EnsureOnline();
        return RequiredMessages().DownloadAsync(media, cancellationToken);
    }

    public Task<MediaReference> UploadMediaAsync(ChatId chatId, MediaUploadRequest media,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chatId);
        ArgumentNullException.ThrowIfNull(media);
        EnsureOnline();
        return RequiredMessages().UploadAsync(chatId, media, progress, cancellationToken);
    }

    public Task<MessageReceipt> SendMessageAsync(ChatId chatId, IReadOnlyList<MessageSegment> segments, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chatId);
        ArgumentNullException.ThrowIfNull(segments);
        if (segments.Count == 0) throw new ArgumentException("At least one message segment is required.", nameof(segments));
        if (segments.Any(segment => segment is null)) throw new ArgumentException("Message segments cannot contain null entries.", nameof(segments));
        EnsureOnline();
        return RequiredMessages().SendAsync(chatId, segments, cancellationToken);
    }

    public Task RecallMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.AccountId != _accountId) throw new ArgumentException("Message key belongs to another account.", nameof(key));
        EnsureOnline();
        return RequiredMessages().RecallAsync(key, cancellationToken);
    }

    public Task MarkReadAsync(ChatId chatId, string? throughMessageId = null, CancellationToken cancellationToken = default)
        => throw new ProtocolCapabilityException(QQBotProtocolCapability.MarkRead,
            "The verified upstream classic QQ implementation has no cross-platform read-report command; local read cursors are not a server acknowledgement.");

    private ProtocolMessageService RequiredMessages() => _messages ?? throw new InvalidOperationException("QQ messaging is unavailable before login.");
}
