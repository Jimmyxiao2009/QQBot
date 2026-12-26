using System.Text.Json;
using System.Text.Json.Serialization;

namespace QQBot.Sdk.Models;

/// <summary>
/// The standard OneBot 11 action response: <c>status</c>, <c>retcode</c>, <c>data</c>, and optional <c>echo</c>.
/// </summary>
/// <remarks>
/// The OneBot 11 specification defines <c>wording</c> neither as a response field nor as a status value.
/// This model preserves a wording value when an implementation supplies it as a compatibility extension.
/// </remarks>
public sealed class OneBotApiResponse
{
    [JsonRequired]
    public string Status { get; init; } = string.Empty;

    [JsonRequired]
    [JsonPropertyName("retcode")]
    public int RetCode { get; init; }

    [JsonRequired]
    public JsonElement Data { get; init; }

    /// <summary>Gets the implementation-defined explanation, when one is present.</summary>
    public string? Wording { get; init; }

    /// <summary>Gets the echoed request value. WebSocket implementations must return it unchanged.</summary>
    public JsonElement? Echo { get; init; }

    /// <summary>Gets whether the operation completed successfully.</summary>
    [JsonIgnore]
    public bool IsSucceeded => Status == "ok";

    /// <summary>
    /// Gets whether an asynchronous operation was accepted. Its final outcome is unknown and this is not success.
    /// </summary>
    [JsonIgnore]
    public bool IsAcceptedAsync => Status == "async";

    /// <summary>Gets whether the operation failed.</summary>
    [JsonIgnore]
    public bool IsFailed => Status == "failed";

    /// <summary>Deserializes <c>data</c> into a caller-selected type.</summary>
    public T? GetData<T>() => Data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        ? default
        : Data.Deserialize<T>(OneBotJson.Options);

    internal static OneBotApiResponse Parse(JsonElement json)
    {
        OneBotApiResponse response;
        try
        {
            response = json.Deserialize<OneBotApiResponse>(OneBotJson.Options)
                ?? throw new OneBotProtocolException("The OneBot response was null.");
        }
        catch (JsonException ex)
        {
            throw new OneBotProtocolException("The OneBot response is not valid standard JSON.", ex);
        }

        Validate(response);
        return response;
    }

    internal static void Validate(OneBotApiResponse response)
    {
        bool valid = response.Status switch
        {
            "ok" => response.RetCode == 0,
            "async" => response.RetCode == 1,
            "failed" => response.RetCode is not (0 or 1),
            _ => false
        };

        if (!valid)
        {
            throw new OneBotProtocolException(
                $"Invalid OneBot response combination: status='{response.Status}', retcode={response.RetCode}.",
                response);
        }
    }
}
