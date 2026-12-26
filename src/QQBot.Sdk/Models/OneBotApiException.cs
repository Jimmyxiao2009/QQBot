using System.Net;

namespace QQBot.Sdk.Models;

/// <summary>An OneBot implementation reported a failed action or rejected an HTTP request.</summary>
public sealed class OneBotApiException : Exception
{
    internal OneBotApiException(
        string action,
        OneBotApiResponse? response,
        int? retCode,
        string? wording,
        HttpStatusCode? httpStatusCode,
        Exception? innerException = null)
        : base(BuildMessage(action, retCode, wording, httpStatusCode), innerException)
    {
        Action = action;
        Response = response;
        RetCode = retCode;
        Wording = wording;
        HttpStatusCode = httpStatusCode;
    }

    /// <summary>Gets the action that was invoked.</summary>
    public string Action { get; }

    /// <summary>Gets the parsed response, if the server supplied a valid OneBot response body.</summary>
    public OneBotApiResponse? Response { get; }

    /// <summary>Gets the implementation return code, or the HTTP-status-derived code when available.</summary>
    public int? RetCode { get; }

    /// <summary>Gets the optional implementation-defined wording. The OneBot 11 standard does not require it.</summary>
    public string? Wording { get; }

    /// <summary>Gets the HTTP status for an HTTP transport failure; otherwise <see langword="null"/>.</summary>
    public HttpStatusCode? HttpStatusCode { get; }

    private static string BuildMessage(string action, int? retCode, string? wording, HttpStatusCode? statusCode)
    {
        string detail = string.IsNullOrWhiteSpace(wording) ? string.Empty : $" {wording}";
        string code = retCode?.ToString() ?? "unknown";
        string http = statusCode is null ? string.Empty : $" HTTP {(int)statusCode} ({statusCode}).";
        return $"OneBot action '{action}' failed with retcode={code}.{http}{detail}";
    }
}
