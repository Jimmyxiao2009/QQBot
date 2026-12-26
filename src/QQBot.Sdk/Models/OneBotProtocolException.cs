namespace QQBot.Sdk.Models;

/// <summary>A peer sent a malformed or internally inconsistent OneBot 11 payload.</summary>
public sealed class OneBotProtocolException : Exception
{
    internal OneBotProtocolException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    internal OneBotProtocolException(string message, OneBotApiResponse response)
        : base(message) => Response = response;

    /// <summary>Gets the inconsistent response, when the error concerns an action response.</summary>
    public OneBotApiResponse? Response { get; }
}
