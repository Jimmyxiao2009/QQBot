namespace QQBot.Sdk.Models;

/// <summary>Provides information about an established WebSocket connection.</summary>
public sealed class OneBotConnectedEventArgs : EventArgs
{
    internal OneBotConnectedEventArgs(Uri uri, OneBotWebSocketMode mode, int attempt)
    {
        Uri = uri;
        Mode = mode;
        Attempt = attempt;
    }

    /// <summary>Gets the connected endpoint.</summary>
    public Uri Uri { get; }

    /// <summary>Gets the direction of the connection.</summary>
    public OneBotWebSocketMode Mode { get; }

    /// <summary>Gets the one-based connection attempt; one denotes the initial connection.</summary>
    public int Attempt { get; }
}
