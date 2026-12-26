using System.Collections.ObjectModel;
using System.Text.Json;
using QQBot.Core.Identity;

namespace QQBot.Core.Models;

public enum MessageSegmentKind { Text, Face, At, Image, Reply, Record, Video, Poke, Forward, Node, Json, Xml }

/// <summary>Base for immutable, ordered rich-message segments.</summary>
public abstract record MessageSegment(MessageSegmentKind Kind)
{
    public MessageSegmentKind Kind { get; } = Kind;

    public static TextSegment Text(string text) => text is null
        ? throw new ArgumentNullException(nameof(text))
        : new TextSegment { Text = text };

    public static FaceSegment Face(string faceId) => new() { FaceId = Required(faceId, nameof(faceId)) };

    public static AtSegment At(string targetId, string? displayName = null) => new()
    {
        TargetId = Required(targetId, nameof(targetId)),
        DisplayName = displayName
    };

    public static ImageSegment Image(MediaReference media, bool isSticker = false) => new()
    {
        Media = media ?? throw new ArgumentNullException(nameof(media)),
        IsSticker = isSticker
    };

    public static ReplySegment Reply(string messageId, ProtocolMessageKey? protocolKey = null) => new()
    {
        MessageId = Required(messageId, nameof(messageId)),
        ProtocolKey = protocolKey
    };

    public static RecordSegment Record(MediaReference media) => new() { Media = media ?? throw new ArgumentNullException(nameof(media)) };
    public static VideoSegment Video(MediaReference media) => new() { Media = media ?? throw new ArgumentNullException(nameof(media)) };

    public static PokeSegment Poke(long targetId)
    {
        if (targetId <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetId));
        return new PokeSegment { TargetId = targetId };
    }

    public static ForwardSegment Forward(string forwardId) => new() { ForwardId = Required(forwardId, nameof(forwardId)) };
    public static NodeSegment Node(string nodeId, AccountId? senderAccountId = null) => new()
    {
        NodeId = Required(nodeId, nameof(nodeId)),
        SenderAccountId = senderAccountId
    };

    public static JsonSegment Json(JsonElement data)
    {
        if (data.ValueKind is JsonValueKind.Undefined)
            throw new ArgumentException("JSON segment data must be defined.", nameof(data));
        return new JsonSegment { Data = data };
    }

    public static XmlSegment Xml(string data) => new() { Data = Required(data, nameof(data)) };

    private static string Required(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.AsSpan().IndexOfAnyInRange('\0', '\u001f') >= 0)
            throw new ArgumentException("Value must be non-empty and contain no control characters.", parameterName);
        return value;
    }
}

public sealed record TextSegment : MessageSegment
{
    internal TextSegment() : base(MessageSegmentKind.Text) { }
    public new string Text { get; init; } = string.Empty;
}

public sealed record FaceSegment : MessageSegment
{
    internal FaceSegment() : base(MessageSegmentKind.Face) { }
    public string FaceId { get; init; } = string.Empty;
}

public sealed record AtSegment : MessageSegment
{
    internal AtSegment() : base(MessageSegmentKind.At) { }
    public string TargetId { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
}

public sealed record ImageSegment : MessageSegment
{
    internal ImageSegment() : base(MessageSegmentKind.Image) { }
    public MediaReference Media { get; init; } = MediaReference.Empty;
    public bool IsSticker { get; init; }
}

public sealed record ReplySegment : MessageSegment
{
    internal ReplySegment() : base(MessageSegmentKind.Reply) { }
    public string MessageId { get; init; } = string.Empty;
    public ProtocolMessageKey? ProtocolKey { get; init; }
}

public sealed record RecordSegment : MessageSegment
{
    internal RecordSegment() : base(MessageSegmentKind.Record) { }
    public MediaReference Media { get; init; } = MediaReference.Empty;
}

public sealed record VideoSegment : MessageSegment
{
    internal VideoSegment() : base(MessageSegmentKind.Video) { }
    public MediaReference Media { get; init; } = MediaReference.Empty;
}

public sealed record PokeSegment : MessageSegment
{
    internal PokeSegment() : base(MessageSegmentKind.Poke) { }
    public long TargetId { get; init; }
}

public sealed record ForwardSegment : MessageSegment
{
    internal ForwardSegment() : base(MessageSegmentKind.Forward) { }
    public string ForwardId { get; init; } = string.Empty;
}

public sealed record NodeSegment : MessageSegment
{
    internal NodeSegment() : base(MessageSegmentKind.Node) { }
    public string NodeId { get; init; } = string.Empty;
    public AccountId? SenderAccountId { get; init; }
}

public sealed record JsonSegment : MessageSegment
{
    internal JsonSegment() : base(MessageSegmentKind.Json) { }
    public JsonElement Data { get; init; }
}

public sealed record XmlSegment : MessageSegment
{
    internal XmlSegment() : base(MessageSegmentKind.Xml) { }
    public string Data { get; init; } = string.Empty;
}

public enum DeliveryKind { Realtime, Historical }

public sealed record ChatMessage(AccountId AccountId, ChatId ChatId, string SenderId, DateTimeOffset SentAt)
{
    private IReadOnlyList<MessageSegment> _segments = Array.Empty<MessageSegment>();
    private ProtocolMessageKey? _protocolKey;
    private DeliveryKind _deliveryKind = DeliveryKind.Realtime;

    public AccountId AccountId { get; } = AccountId;
    public ChatId ChatId { get; } = ChatId;
    public string SenderId { get; } = SenderId;
    public DateTimeOffset SentAt { get; } = SentAt;

    public string SenderName { get; init; } = string.Empty;
    public bool IsMine { get; init; }
    public string? GroupName { get; init; }
    public ProtocolMessageKey? ProtocolKey
    {
        get => _protocolKey;
        init
        {
            if (value is { } key && (key.AccountId != AccountId || key.ChatId != ChatId))
                throw new ArgumentException("Protocol key must belong to the message account and chat.", nameof(value));
            _protocolKey = value;
        }
    }

    public DeliveryKind DeliveryKind
    {
        get => _deliveryKind;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _deliveryKind = value;
        }
    }
    public bool MentionsMe { get; init; }

    public IReadOnlyList<MessageSegment> Segments
    {
        get => _segments;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Any(segment => segment is null))
                throw new ArgumentException("Message segments cannot contain null entries.", nameof(value));
            _segments = Array.AsReadOnly(value.ToArray());
        }
    }

    public string PlainText => string.Concat(Segments.OfType<TextSegment>().Select(segment => segment.Text));
}
