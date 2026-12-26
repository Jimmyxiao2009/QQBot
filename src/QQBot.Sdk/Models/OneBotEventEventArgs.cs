namespace QQBot.Sdk.Models;

/// <summary>Provides a validated OneBot event to a WebSocket subscriber.</summary>
public sealed class OneBotEventEventArgs : EventArgs
{
    internal OneBotEventEventArgs(OneBotEvent @event) => Event = @event;

    /// <summary>Gets the validated event and its original JSON payload.</summary>
    public OneBotEvent Event { get; }
}
