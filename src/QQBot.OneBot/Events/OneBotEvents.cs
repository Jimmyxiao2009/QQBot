using System.Text.Json;

namespace QQBot.OneBot.Events;

public sealed record OneBotSender
{
    public long? UserId { get; init; }
    public string? Nickname { get; init; }
    public string? Card { get; init; }
    public string? Sex { get; init; }
    public int? Age { get; init; }
    public string? Area { get; init; }
    public string? Level { get; init; }
    public string? Role { get; init; }
    public string? Title { get; init; }
}

public sealed record OneBotAnonymous(long Id, string Name, string Flag);

public sealed record OneBotQuickOperations
{
    public JsonElement? Reply { get; init; }
    public bool? AutoEscape { get; init; }
    public bool? AtSender { get; init; }
    public bool? Delete { get; init; }
    public bool? Kick { get; init; }
    public bool? Ban { get; init; }
    public int? BanDuration { get; init; }
    public bool? Approve { get; init; }
    public string? Remark { get; init; }
    public string? Reason { get; init; }
}

public abstract record OneBotEvent
{
    public required long SelfId { get; init; }
    public required long Time { get; init; }
    public required string PostType { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? ExtraFields { get; init; }
}

public sealed record OneBotMessageEvent : OneBotEvent
{
    public required string MessageType { get; init; }
    public required string SubType { get; init; }
    /// <summary>Persisted positive Int64 ID, compatible with the standard's int32 subset.</summary>
    public required long MessageId { get; init; }
    public required long UserId { get; init; }
    public required JsonElement Message { get; init; }
    public required string RawMessage { get; init; }
    public OneBotSender? Sender { get; init; }
    public long? GroupId { get; init; }
    public OneBotAnonymous? Anonymous { get; init; }
    public int? Font { get; init; }
    public OneBotQuickOperations? QuickOperations { get; init; }
}

public sealed record OneBotNoticeEvent : OneBotEvent
{
    public required string NoticeType { get; init; }
    public string? SubType { get; init; }
    public long? GroupId { get; init; }
    public long? UserId { get; init; }
    public long? OperatorId { get; init; }
    public long? Duration { get; init; }
    public long? MessageId { get; init; }
    public long? TargetId { get; init; }
    public string? HonorType { get; init; }
    public JsonElement? File { get; init; }
}

public sealed record OneBotRequestEvent : OneBotEvent
{
    public required string RequestType { get; init; }
    public string? SubType { get; init; }
    public long? GroupId { get; init; }
    public required long UserId { get; init; }
    public string? Comment { get; init; }
    public required string Flag { get; init; }
    public OneBotQuickOperations? QuickOperations { get; init; }
}

public sealed record OneBotMetaEvent : OneBotEvent
{
    public required string MetaEventType { get; init; }
    public string? SubType { get; init; }
    public bool? Online { get; init; }
    public bool? Good { get; init; }
    public long? Interval { get; init; }
}

/// <summary>Projection only: this class does not connect to QQ or assert real protocol compatibility.</summary>
public static class OneBotEventSerializer
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "time", "self_id", "post_type", "message_type", "sub_type", "message_id", "user_id", "group_id",
        "message", "raw_message", "font", "sender", "anonymous", "notice_type", "operator_id", "duration",
        "target_id", "honor_type", "file", "request_type", "comment", "flag", "meta_event_type", "status", "interval",
        "reply", "auto_escape", "at_sender", "delete", "kick", "ban", "ban_duration", "approve", "remark", "reason"
    };

    public static JsonElement Serialize(OneBotEvent value)
    {
        ArgumentNullException.ThrowIfNull(value);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("time", value.Time);
            writer.WriteNumber("self_id", value.SelfId);
            writer.WriteString("post_type", value.PostType);
            switch (value)
            {
                case OneBotMessageEvent message:
                    Require(message.PostType == "message", "Message events must have post_type 'message'.");
                    Require(message.MessageType is "private" or "group", "Invalid message_type.");
                    Require(message.Message is { ValueKind: JsonValueKind.String or JsonValueKind.Array }, "Event message must be a string or an array of segments.");
                    Require(message.MessageType != "group" || message.GroupId.HasValue, "Group messages require group_id.");
                    writer.WriteString("message_type", message.MessageType);
                    writer.WriteString("sub_type", message.SubType);
                    writer.WriteNumber("message_id", message.MessageId);
                    if (message.GroupId is { } groupId) writer.WriteNumber("group_id", groupId);
                    writer.WriteNumber("user_id", message.UserId);
                    if (message.Anonymous is { } anonymous)
                    {
                        writer.WriteStartObject("anonymous");
                        writer.WriteNumber("id", anonymous.Id);
                        writer.WriteString("name", anonymous.Name);
                        writer.WriteString("flag", anonymous.Flag);
                        writer.WriteEndObject();
                    }
                    writer.WritePropertyName("message");
                    message.Message.WriteTo(writer);
                    writer.WriteString("raw_message", message.RawMessage);
                    if (message.Font is { } font) writer.WriteNumber("font", font);
                    if (message.Sender is { } sender)
                    {
                        writer.WriteStartObject("sender");
                        WriteNullable(writer, "user_id", sender.UserId);
                        WriteString(writer, "nickname", sender.Nickname);
                        WriteString(writer, "card", sender.Card);
                        WriteString(writer, "sex", sender.Sex);
                        WriteNullable(writer, "age", sender.Age);
                        WriteString(writer, "area", sender.Area);
                        WriteString(writer, "level", sender.Level);
                        WriteString(writer, "role", sender.Role);
                        WriteString(writer, "title", sender.Title);
                        writer.WriteEndObject();
                    }
                    WriteQuickOperations(writer, message.QuickOperations);
                    break;
                case OneBotNoticeEvent notice:
                    Require(notice.PostType == "notice", "Notice events must have post_type 'notice'.");
                    writer.WriteString("notice_type", notice.NoticeType);
                    WriteString(writer, "sub_type", notice.SubType);
                    WriteNullable(writer, "group_id", notice.GroupId);
                    WriteNullable(writer, "operator_id", notice.OperatorId);
                    WriteNullable(writer, "user_id", notice.UserId);
                    WriteNullable(writer, "target_id", notice.TargetId);
                    WriteNullable(writer, "message_id", notice.MessageId);
                    WriteNullable(writer, "duration", notice.Duration);
                    WriteString(writer, "honor_type", notice.HonorType);
                    if (notice.File is { } file)
                    {
                        writer.WritePropertyName("file");
                        file.WriteTo(writer);
                    }
                    break;
                case OneBotRequestEvent request:
                    Require(request.PostType == "request", "Request events must have post_type 'request'.");
                    writer.WriteString("request_type", request.RequestType);
                    WriteString(writer, "sub_type", request.SubType);
                    WriteNullable(writer, "group_id", request.GroupId);
                    writer.WriteNumber("user_id", request.UserId);
                    WriteString(writer, "comment", request.Comment);
                    writer.WriteString("flag", request.Flag);
                    WriteQuickOperations(writer, request.QuickOperations);
                    break;
                case OneBotMetaEvent meta:
                    Require(meta.PostType == "meta_event", "Meta events must have post_type 'meta_event'.");
                    writer.WriteString("meta_event_type", meta.MetaEventType);
                    WriteString(writer, "sub_type", meta.SubType);
                    if (meta.MetaEventType == "heartbeat")
                    {
                        writer.WriteStartObject("status");
                        if (meta.Online.HasValue) writer.WriteBoolean("online", meta.Online.Value);
                        if (meta.Good.HasValue) writer.WriteBoolean("good", meta.Good.Value);
                        writer.WriteEndObject();
                        WriteNullable(writer, "interval", meta.Interval);
                    }
                    break;
                default:
                    throw new ArgumentException("Unsupported OneBot event DTO.", nameof(value));
            }
            var extraNames = new HashSet<string>(StringComparer.Ordinal);
            if (value.ExtraFields is not null)
                foreach (var pair in value.ExtraFields)
                {
                    if (Reserved.Contains(pair.Key) || !extraNames.Add(pair.Key))
                        throw new ArgumentException($"Duplicate or reserved event field '{pair.Key}'.", nameof(value));
                    writer.WritePropertyName(pair.Key);
                    pair.Value.WriteTo(writer);
                }
            writer.WriteEndObject();
        }
        return JsonElement.Parse(stream.ToArray());
    }

    private static void WriteQuickOperations(Utf8JsonWriter writer, OneBotQuickOperations? quick)
    {
        if (quick is null) return;
        if (quick.Reply is { } reply)
        {
            Require(reply.ValueKind is JsonValueKind.String or JsonValueKind.Array or JsonValueKind.Object,
                "Quick-operation reply must be a string, segment array, or segment object.");
            writer.WritePropertyName("reply");
            reply.WriteTo(writer);
        }
        if (quick.AutoEscape is { } autoEscape) writer.WriteBoolean("auto_escape", autoEscape);
        if (quick.AtSender is { } atSender) writer.WriteBoolean("at_sender", atSender);
        if (quick.Delete is { } delete) writer.WriteBoolean("delete", delete);
        if (quick.Kick is { } kick) writer.WriteBoolean("kick", kick);
        if (quick.Ban is { } ban) writer.WriteBoolean("ban", ban);
        if (quick.BanDuration is { } duration)
        {
            Require(duration is >= 0 and <= 2592000, "Quick-operation ban_duration is outside the supported range.");
            writer.WriteNumber("ban_duration", duration);
        }
        if (quick.Approve is { } approve) writer.WriteBoolean("approve", approve);
        WriteString(writer, "remark", quick.Remark);
        WriteString(writer, "reason", quick.Reason);
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, long? value)
    {
        if (value.HasValue) writer.WriteNumber(name, value.Value);
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, int? value)
    {
        if (value.HasValue) writer.WriteNumber(name, value.Value);
    }

    private static void WriteString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null) writer.WriteString(name, value);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}
