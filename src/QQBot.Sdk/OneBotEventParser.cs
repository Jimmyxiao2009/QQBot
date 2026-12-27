using System.Buffers;
using System.Text.Json;
using QQBot.Sdk.Models;

namespace QQBot.Sdk;

/// <summary>Validates the required base fields shared by all OneBot 11 events.</summary>
public static class OneBotEventParser
{
    private static readonly HashSet<string> PostTypes = new(StringComparer.Ordinal)
    {
        "message", "notice", "request", "meta_event"
    };

    /// <summary>Parses UTF-8 JSON and validates the required base fields.</summary>
    /// <exception cref="OneBotProtocolException">The JSON or a required field is invalid.</exception>
    public static OneBotEvent Parse(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            // JsonDocument accepts a ReadOnlySequence<byte>, not a ReadOnlySpan<byte>.
            // Materialize a single-segment sequence while preserving the span-based API.
            using JsonDocument document = JsonDocument.Parse(new ReadOnlySequence<byte>(utf8Json.ToArray()));
            return Parse(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new OneBotProtocolException("The event is not valid JSON.", ex);
        }
    }

    /// <summary>Parses a JSON string and validates the required base fields.</summary>
    /// <exception cref="OneBotProtocolException">The JSON or a required field is invalid.</exception>
    public static OneBotEvent Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return Parse(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new OneBotProtocolException("The event is not valid JSON.", ex);
        }
    }

    /// <summary>Parses a JSON element and validates <c>time</c>, <c>self_id</c>, and <c>post_type</c>.</summary>
    /// <remarks>Event-specific fields are intentionally left to the consumer.</remarks>
    /// <exception cref="OneBotProtocolException">The JSON or a required field is invalid.</exception>
    public static OneBotEvent Parse(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new OneBotProtocolException("An OneBot event must be a JSON object.");
        }

        if (!json.TryGetProperty("time", out JsonElement time)
            || time.ValueKind != JsonValueKind.Number
            || !time.TryGetInt64(out long timestamp))
        {
            throw new OneBotProtocolException("An OneBot event requires an int64 'time' field.");
        }

        if (!json.TryGetProperty("self_id", out JsonElement selfId)
            || selfId.ValueKind != JsonValueKind.Number
            || !selfId.TryGetInt64(out long robotId))
        {
            throw new OneBotProtocolException("An OneBot event requires an int64 'self_id' field.");
        }

        if (!json.TryGetProperty("post_type", out JsonElement postType)
            || postType.ValueKind != JsonValueKind.String)
        {
            throw new OneBotProtocolException(
                "An OneBot event requires 'post_type' to be message, notice, request, or meta_event.");
        }

        string? category = postType.GetString();
        if (category is null || !PostTypes.Contains(category))
        {
            throw new OneBotProtocolException(
                "An OneBot event requires 'post_type' to be message, notice, request, or meta_event.");
        }

        return new OneBotEvent(timestamp, robotId, category, json);
    }

    /// <summary>Attempts to parse an event without throwing.</summary>
    public static bool TryParse(string json, out OneBotEvent? @event)
    {
        try
        {
            @event = Parse(json);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or OneBotProtocolException)
        {
            @event = null;
            return false;
        }
    }
}
