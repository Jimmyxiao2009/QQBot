using System.Text.Json;

namespace QQBot.OneBot;

/// <summary>Strict OneBot 11 request envelope. Unknown JSON members are rejected by the dispatcher.</summary>
public sealed record OneBotRequest
{
    public required string Action { get; init; }
    public JsonElement Params { get; init; } = JsonDocument.Parse("{}").RootElement.Clone();
    public JsonElement? Echo { get; init; }
    public bool HasEcho { get; init; }
    public CancellationToken CancellationToken { get; init; }
}

/// <summary>OneBot response envelope. Failed responses never carry a data payload.</summary>
public sealed record OneBotResponse
{
    public required string Status { get; init; }
    public required int Retcode { get; init; }
    public JsonElement? Data { get; init; }
    public required string? Wording { get; init; }
    public JsonElement? Echo { get; init; }
    public bool HasEcho { get; init; }

    public static OneBotResponse Ok(JsonElement? data = null, JsonElement? echo = null, string status = "ok", bool hasEcho = false)
    {
        if (status is not ("ok" or "async")) throw new ArgumentException("Response status must be 'ok' or 'async'.", nameof(status));
        return new OneBotResponse
        {
            Status = status,
            Retcode = status == "async" ? 1 : 0,
            Data = status == "async" ? null : data,
            Wording = string.Empty,
            Echo = echo,
            HasEcho = hasEcho
        };
    }

    public static OneBotResponse Async(JsonElement? echo = null, bool hasEcho = false) =>
        Ok(null, echo, "async", hasEcho);

    public static OneBotResponse Fail(int retcode, string wording, JsonElement? echo = null, bool hasEcho = false)
    {
        if (retcode is 0 or 1) throw new ArgumentOutOfRangeException(nameof(retcode), "Failure retcode cannot be 0 (ok) or 1 (async).");
        return new OneBotResponse
        {
            Status = "failed",
            Retcode = retcode,
            Data = null,
            Wording = string.IsNullOrWhiteSpace(wording) ? "OneBot operation failed" : wording,
            Echo = echo,
            HasEcho = hasEcho
        };
    }

    public JsonElement ToJsonElement()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("status", Status);
            writer.WriteNumber("retcode", Retcode);
            writer.WritePropertyName("data");
            if (Data is { } data) data.WriteTo(writer); else writer.WriteNullValue();
            writer.WriteString("wording", Wording);
            if (HasEcho)
            {
                writer.WritePropertyName("echo");
                if (Echo is { } echo) echo.WriteTo(writer); else writer.WriteNullValue();
            }
            writer.WriteEndObject();
        }
        return JsonElement.Parse(stream.ToArray());
    }
}

public static class OneBotRetCodes
{
    public const int Success = 0;
    public const int InvalidRequest = 1000;
    public const int UnsupportedApi = 1400;
    public const int ResourcePolicyRejected = 1501;
    public const int OperationFailed = 1500;
    public const int SendOutcomeUnknown = 1502;
    public const int InternalError = 2000;
}

/// <summary>Implemented-specific error categories; the standard requires nonzero failure, not a universal code table.</summary>
public enum OneBotOperationErrorKind
{
    InvalidRequest,
    Unsupported,
    ResourcePolicy,
    OperationFailed,
    Internal
}

public sealed class OneBotOperationException : Exception
{
    public int Retcode { get; }
    public bool IsUnsupported { get; }

    public OneBotOperationException(int retcode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        if (retcode is 0 or 1) throw new ArgumentOutOfRangeException(nameof(retcode), "Operation failure retcode cannot be 0 (ok) or 1 (async).");
        Retcode = retcode;
        IsUnsupported = retcode == OneBotRetCodes.UnsupportedApi;
    }

    public static OneBotOperationException Unsupported(string message, Exception? innerException = null) =>
        new(OneBotRetCodes.UnsupportedApi, message, innerException);
}

public static class OneBotJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };
}
