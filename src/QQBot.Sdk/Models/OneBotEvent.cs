using System.Text.Json;

namespace QQBot.Sdk.Models;

/// <summary>An OneBot 11 event with validated base fields and its original JSON payload.</summary>
public sealed class OneBotEvent
{
    /// <summary>Creates an event from its base fields and an owned copy of its JSON payload.</summary>
    public OneBotEvent(long time, long selfId, string postType, JsonElement raw)
    {
        Time = time;
        SelfId = selfId;
        PostType = postType;
        Raw = raw.Clone();
    }

    /// <summary>Gets the event timestamp (Unix seconds, as defined by OneBot 11).</summary>
    public long Time { get; }

    /// <summary>Gets the QQ number of the robot that received the event.</summary>
    public long SelfId { get; }

    /// <summary>Gets the event category: <c>message</c>, <c>notice</c>, <c>request</c>, or <c>meta_event</c>.</summary>
    public string PostType { get; }

    /// <summary>Gets an owned copy of the complete event payload.</summary>
    public JsonElement Raw { get; }

    /// <summary>Tries to read an optional event-specific property.</summary>
    public bool TryGetProperty(string name, out JsonElement value) => Raw.TryGetProperty(name, out value);
}
