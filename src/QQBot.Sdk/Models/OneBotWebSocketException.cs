namespace QQBot.Sdk.Models;

/// <summary>An OneBot WebSocket connection closed, failed, or could not transmit an action.</summary>
public sealed class OneBotWebSocketException : Exception
{
    internal OneBotWebSocketException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
