using System.Text.Json;

namespace QQBot.Protocol.Messaging;

public enum MessageKind { Text, Image, File, System }

/// <summary>Protocol-owned message snapshot. No UI notifications or Core dependencies.</summary>
public sealed class ProtocolMessage
{
    public string Id { get; set; } = string.Empty;
    public string PeerId { get; set; } = string.Empty;
    public string SenderId { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public bool IsMine { get; set; }
    public bool InGroup { get; set; }
    public string? GroupId { get; set; }
    public DateTimeOffset Time { get; set; }
    public MessageKind Kind { get; set; }
    public string? Text { get; set; }
    public string? FileName { get; set; }
    public long FileSize { get; set; }
    public string? FileId { get; set; }
    public byte[]? FileUuidBytes { get; set; }
    public int FileBusId { get; set; }
    public string? ReplyText { get; set; }
    public bool MentionsMe { get; set; }
    public string? ImageUri { get; set; }
    public List<string>? ImageFallbackUris { get; set; }
    public byte[]? ImageMd5 { get; set; }
    public ulong ImageGroupFileId { get; set; }
    public string? ImageResId { get; set; }
    public byte[]? ImageNtIndexNode { get; set; }
    public IReadOnlyList<ProtocolMessageImage>? ImageItems => _images;
    IReadOnlyList<ProtocolMessageImage>? _images;

    public bool HasImage => !string.IsNullOrEmpty(ImageUri);

    public string Preview => Kind == MessageKind.System ? (Text ?? string.Empty) :
        !string.IsNullOrEmpty(FileName) ? "[文件] " + FileName :
        HasImage ? (ImageItems is { Count: > 1 } ? "[" + ImageItems.Count + "张图片]" : "[图片]") +
            (string.IsNullOrEmpty(Text) ? string.Empty : " " + Text) : (Text ?? string.Empty);

    /// <summary>Attaches the first image's protocol data and copies chat context to the rest.</summary>
    public void SetImages(IReadOnlyList<ProtocolMessageImage> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0) return;
        ProtocolMessageImage first = images[0];
        ImageUri = first.ImageUri;
        ImageFallbackUris = first.ImageFallbackUris;
        ImageMd5 = first.ImageMd5;
        ImageGroupFileId = first.ImageGroupFileId;
        ImageResId = first.ImageResId;
        ImageNtIndexNode = first.ImageNtIndexNode;
        var parts = new List<ProtocolMessageImage> { first };
        for (int i = 1; i < images.Count; i++)
        {
            var part = images[i];
            part.InGroup = InGroup;
            part.GroupId = GroupId;
            part.PeerId = PeerId;
            part.SenderId = SenderId;
            part.IsMine = IsMine;
            part.Id = Id;
            parts.Add(part);
        }
        _images = parts;
    }
}

public sealed class ProtocolMessageImage
{
    public MessageKind Kind { get; set; } = MessageKind.Image;
    public string ImageUri { get; set; } = string.Empty;
    public List<string>? ImageFallbackUris { get; set; }
    public byte[]? ImageMd5 { get; set; }
    public ulong ImageGroupFileId { get; set; }
    public string? ImageResId { get; set; }
    public byte[]? ImageNtIndexNode { get; set; }
    public bool InGroup { get; set; }
    public string? GroupId { get; set; }
    public string? PeerId { get; set; }
    public string? SenderId { get; set; }
    public bool IsMine { get; set; }
    public string? Id { get; set; }
}

public sealed record ProtocolChatTarget(string PeerId, bool IsGroup, string Title)
{
    public string Key => (IsGroup ? "g:" : "f:") + PeerId;
}

public sealed record ProtocolGroupFile
{
    public string FileId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsFolder { get; init; }
    public int FileCount { get; init; }
    public long Size { get; init; }
    public int BusId { get; init; }
    public string Uploader { get; init; } = string.Empty;
    public ulong UploaderId { get; init; }
    public DateTimeOffset UploadTime { get; init; }
}

public sealed class ProtocolGroupFilePage
{
    public List<ProtocolGroupFile> Items { get; } = new();
    public uint NextIndex { get; set; }
    public byte[]? Context { get; set; }
}

/// <summary>Minimal immutable JSON helpers used by the upstream card parser.</summary>
public static class CardJson
{
    public static string? GetString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static long? GetLong(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number) return (long)value.GetDouble();
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out var number)) return number;
        return null;
    }

    public static JsonElement? GetObject(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : null;
}
