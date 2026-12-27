using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace QQBot.OneBot.Messages;

/// <summary>A lossless OneBot segment. Values remain JSON values so array-only node content is not stringified.</summary>
public readonly struct MessageSegment : IEquatable<MessageSegment>
{
    public MessageSegment(string Type, IReadOnlyDictionary<string, JsonElement>? Data)
    {
        this.Type = Type;
        this.Data = Data;
    }

    public string Type { get; }
    public IReadOnlyDictionary<string, JsonElement>? Data { get; }

    public static MessageSegment Text(string text) => new("text", new Dictionary<string, JsonElement>
    {
        ["text"] = JsonSerializer.SerializeToElement(text)
    });

    public JsonElement? GetData(string key) => Data is not null && Data.TryGetValue(key, out var value) ? value : null;

    public string? GetString(string key) => GetData(key) is { } value && value.ValueKind == JsonValueKind.String
        ? value.GetString()
        : null;

    public JsonElement ToJsonElement()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", Type);
            writer.WritePropertyName("data");
            WriteData(writer, Data);
            writer.WriteEndObject();
        }
        return JsonElement.Parse(stream.ToArray());
    }

    public bool Equals(MessageSegment other) =>
        string.Equals(Type, other.Type, StringComparison.Ordinal) && DataEquals(Data, other.Data);

    public override bool Equals(object? obj) => obj is MessageSegment other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Type, StringComparer.Ordinal);
        if (Data is not null)
            foreach (var pair in Data.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                hash.Add(pair.Key, StringComparer.Ordinal);
                hash.Add(pair.Value.GetRawText(), StringComparer.Ordinal);
            }
        return hash.ToHashCode();
    }

    public static bool operator ==(MessageSegment left, MessageSegment right) => left.Equals(right);
    public static bool operator !=(MessageSegment left, MessageSegment right) => !left.Equals(right);

    private static bool DataEquals(IReadOnlyDictionary<string, JsonElement>? left, IReadOnlyDictionary<string, JsonElement>? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Count != right.Count) return false;
        return left.All(pair => right.TryGetValue(pair.Key, out var value) && pair.Value.GetRawText() == value.GetRawText());
    }

    internal static void WriteData(Utf8JsonWriter writer, IReadOnlyDictionary<string, JsonElement>? data)
    {
        if (data is null)
        {
            writer.WriteNullValue();
            return;
        }
        writer.WriteStartObject();
        foreach (var pair in data)
        {
            writer.WritePropertyName(pair.Key);
            pair.Value.WriteTo(writer);
        }
        writer.WriteEndObject();
    }

}

public sealed class CqCodecException : FormatException
{
    public int ErrorCode { get; }

    public CqCodecException(string message) : this(OneBotRetCodes.InvalidRequest, message) { }

    public CqCodecException(string message, Exception innerException)
        : this(OneBotRetCodes.InvalidRequest, message, innerException) { }

    public CqCodecException(int errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }
}

/// <summary>Strict CQ string codec and lossless array projection. No network or filesystem access.</summary>
public static class CqCodec
{
    public static IReadOnlyList<MessageSegment> Parse(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var result = new List<MessageSegment>();
        var position = 0;
        while (position < message.Length)
        {
            var open = message.IndexOf("[CQ:", position, StringComparison.Ordinal);
            var end = open < 0 ? message.Length : open;
            var plain = DecodeEntities(message[position..end], decodeComma: false);
            if (plain.Length > 0) result.Add(MessageSegment.Text(plain));
            if (open < 0) break;
            var close = FindCqClose(message, open + 4);
            if (close < 0) throw Malformed("Unterminated CQ code.");
            result.Add(ParseSegment(message[(open + 4)..close]));
            position = close + 1;
        }
        return result;
    }

    public static string Serialize(IEnumerable<MessageSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var builder = new StringBuilder();
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment.Type) || segment.Type.Any(static c => char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '='))
                throw Malformed("CQ type must be non-empty and cannot contain ',', '[', ']' or '='.");
            if (segment.Type == "text")
            {
                var text = segment.GetString("text") ?? throw Malformed("A text segment requires a string 'text' value.");
                builder.Append(EscapeText(text));
                continue;
            }
            builder.Append("[CQ:").Append(segment.Type);
            if (segment.Data is not null)
            {
                foreach (var pair in segment.Data)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Key.Any(static c => char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '='))
                        throw Malformed("CQ parameter names must be non-empty and cannot contain ',', '[', ']' or '='.");
                    builder.Append(',').Append(pair.Key).Append('=').Append(EncodeCqValue(pair.Value));
                }
            }
            builder.Append(']');
        }
        return builder.ToString();
    }

    public static string EscapeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("[", "&#91;", StringComparison.Ordinal)
            .Replace("]", "&#93;", StringComparison.Ordinal);
    }

    public static string EscapeParameter(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("[", "&#91;", StringComparison.Ordinal)
            .Replace("]", "&#93;", StringComparison.Ordinal)
            .Replace(",", "&#44;", StringComparison.Ordinal);
    }

    public static string UnescapeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("&#91;", "[", StringComparison.Ordinal)
            .Replace("&#93;", "]", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
    }

    public static string UnescapeParameter(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Replace("&#44;", ",", StringComparison.Ordinal)
            .Replace("&#91;", "[", StringComparison.Ordinal)
            .Replace("&#93;", "]", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
    }

    public static MessageSegment[] ParseArray(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().Select(ParseSegmentObject).ToArray(),
        JsonValueKind.Object => [ParseSegmentObject(value)],
        _ => throw Malformed("A message must be a string, a segment object, or an array of segment objects.")
    };

    public static JsonElement ToJsonElement(IEnumerable<MessageSegment> segments)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartArray();
            foreach (var segment in segments) segment.ToJsonElement().WriteTo(writer);
            writer.WriteEndArray();
        }
        return JsonElement.Parse(stream.ToArray());
    }

    private static MessageSegment ParseSegmentObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Malformed("Each message segment must be an object.");
        var segmentFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
            if (!segmentFields.Add(field.Name)) throw Malformed($"Duplicate segment field '{field.Name}'.");
        if (!value.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(type.GetString()))
            throw Malformed("A message segment requires a non-empty string 'type'.");
        if (type.GetString()!.Any(static c => char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '=')) throw Malformed("Invalid message segment type.");
        IReadOnlyDictionary<string, JsonElement>? data = null;
        if (value.TryGetProperty("data", out var dataElement) && dataElement.ValueKind != JsonValueKind.Null)
        {
            if (dataElement.ValueKind != JsonValueKind.Object) throw Malformed("Segment 'data' must be an object or null.");
            var dataFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in dataElement.EnumerateObject())
                if (!dataFields.Add(field.Name)) throw Malformed($"Duplicate segment data field '{field.Name}'.");
            data = dataElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
            foreach (var pair in data)
                if (type.GetString() == "node" && pair.Key == "content" && pair.Value.ValueKind == JsonValueKind.Array)
                    _ = ParseArray(pair.Value);
            if (type.GetString() == "text" && (!data.TryGetValue("text", out var text) || text.ValueKind != JsonValueKind.String))
                throw Malformed("A text segment requires a string 'text' value.");
            foreach (var pair in data)
            {
                if (type.GetString() == "node" && pair.Key == "content" && pair.Value.ValueKind is JsonValueKind.Array or JsonValueKind.String) continue;
                if (pair.Value.ValueKind != JsonValueKind.String) throw Malformed($"Segment parameter '{pair.Key}' must be a string.");
            }
        }
        else if (type.GetString() == "text") throw Malformed("A text segment requires a string 'text' value.");
        return new MessageSegment(type.GetString()!, data);
    }

    private static MessageSegment ParseSegment(string body)
    {
        var comma = body.IndexOf(',');
        var type = comma < 0 ? body : body[..comma];
        if (type.Length == 0 || type.Any(static c => char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '='))
            throw Malformed("CQ type must be non-empty and cannot contain whitespace, ',', '[', ']' or '='.");
        var data = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (comma >= 0)
        {
            var parameters = body[(comma + 1)..];
            if (parameters.Length == 0) throw Malformed("CQ parameter list cannot end with a comma.");
            var start = 0;
            while (true)
            {
                var end = parameters.IndexOf(',', start);
                var part = end < 0 ? parameters[start..] : parameters[start..end];
                var equals = part.IndexOf('=');
                if (equals <= 0) throw Malformed("Every CQ parameter must have the form name=value.");
                var name = part[..equals];
                if (name.Any(static c => char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '=')) throw Malformed("Invalid CQ parameter name.");
                if (!data.TryAdd(name, JsonSerializer.SerializeToElement(UnescapeParameter(part[(equals + 1)..]))))
                    throw Malformed($"Duplicate CQ parameter '{name}'.");
                if (end < 0) break;
                start = end + 1;
            }
        }
        if (type == "text")
        {
            if (!data.TryGetValue("text", out var text)) throw Malformed("A text segment requires a 'text' value.");
            return MessageSegment.Text(text.GetString()!);
        }
        return new MessageSegment(type, data);
    }

    private static int FindCqClose(string message, int start)
    {
        for (var i = start; i < message.Length; i++)
        {
            if (message[i] == '[') throw Malformed("Unescaped '[' is not allowed inside a CQ code.");
            if (message[i] != ']') continue;
            return i;
        }
        return -1;
    }

    private static string DecodeEntities(string value, bool decodeComma)
    {
        if (decodeComma) value = value.Replace("&#44;", ",", StringComparison.Ordinal);
        return value.Replace("&#91;", "[", StringComparison.Ordinal)
            .Replace("&#93;", "]", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
    }

    private static string EncodeCqValue(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return EscapeParameter(value.GetString()!);
        throw Malformed("Only string values (or nested node.content) can be represented as CQ parameters.");
    }

    private static CqCodecException Malformed(string message) => new(OneBotRetCodes.InvalidRequest, message);
}
