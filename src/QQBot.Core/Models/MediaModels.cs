using QQBot.Core.Identity;

namespace QQBot.Core.Models;

/// <summary>Protocol-owned media reference. Binary content is streamed separately.</summary>
public sealed record MediaReference
{
    public static MediaReference Empty { get; } = new(string.Empty, string.Empty, string.Empty, 0, null, null);

    public MediaReference(string mediaId, string fileName, string contentType, long size, string? url, string? sha256)
    {
        MediaId = ValidateOptional(mediaId, nameof(mediaId));
        FileName = ValidateOptional(fileName, nameof(fileName));
        ContentType = ValidateOptional(contentType, nameof(contentType));
        if (size < 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        Url = string.IsNullOrWhiteSpace(url) ? null : url;
        Sha256 = string.IsNullOrWhiteSpace(sha256) ? null : sha256;
    }

    public string MediaId { get; }
    public string FileName { get; }
    public string ContentType { get; }
    public long Size { get; }
    public string? Url { get; }
    public string? Sha256 { get; }

    private static string ValidateOptional(string value, string name)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 4096 || value.AsSpan().IndexOfAnyInRange('\0', '\u001f') >= 0)
            throw new ArgumentException("Media metadata must be bounded and contain no control characters.", name);
        return value;
    }
}

public sealed record MediaUploadRequest(Stream Content, string FileName, string ContentType)
{
    public long? Size { get; init; }
}

public sealed record MessageReceipt(AccountId AccountId, ChatId ChatId, string MessageId, DateTimeOffset SentAt)
{
    public ProtocolMessageKey? ProtocolKey { get; init; }
}
