namespace QQBot.Sdk;

/// <summary>Selects which side initiates an OneBot 11 WebSocket connection.</summary>
public enum OneBotWebSocketMode
{
    /// <summary>The SDK connects to the OneBot implementation's forward WebSocket server.</summary>
    Forward,

    /// <summary>The OneBot implementation connects to this SDK's reverse WebSocket server.</summary>
    Reverse
}

/// <summary>The service role of a WebSocket connection, as defined by OneBot 11.</summary>
public enum OneBotWebSocketRole
{
    /// <summary>API calls only. Corresponds to reverse header <c>X-Client-Role: API</c>.</summary>
    Api,

    /// <summary>Events only. Corresponds to reverse header <c>X-Client-Role: Event</c>.</summary>
    Event,

    /// <summary>API calls and events on one connection. Corresponds to reverse header <c>X-Client-Role: Universal</c>.</summary>
    Universal
}

/// <summary>Configuration for <see cref="OneBotWebSocketClient"/>.</summary>
public sealed class OneBotWebSocketOptions
{
    /// <summary>The forward server URI or reverse server URI, according to <see cref="Mode"/>.</summary>
    public required Uri Uri { get; init; }

    /// <summary>Gets or sets whether the SDK initiates the connection. The default is forward.</summary>
    public OneBotWebSocketMode Mode { get; init; } = OneBotWebSocketMode.Forward;

    /// <summary>Gets or sets the local service role. The default is Universal.</summary>
    /// <remarks>
    /// A forward peer determines the remote service from its path. This role limits what the SDK permits locally;
    /// create an API and an Event client when using non-universal reverse connections.
    /// </remarks>
    public OneBotWebSocketRole Role { get; init; } = OneBotWebSocketRole.Universal;

    /// <summary>The optional access token, sent as <c>Authorization: Bearer &lt;token&gt;</c>.</summary>
    public string? AccessToken { get; init; }

    /// <summary>The robot QQ number sent in reverse <c>X-Self-ID</c>. Required in reverse mode.</summary>
    public long? SelfId { get; init; }

    /// <summary>Gets or sets the timeout for each connection attempt. The default is 10 seconds.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Gets or sets the timeout for an API call after its frame is sent. The default is 30 seconds.</summary>
    public TimeSpan ApiTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets or sets the TCP WebSocket keepalive interval. The default is 30 seconds.</summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets or sets the maximum accepted incoming frame/message size. The default is 16 MiB.</summary>
    public int MaxReceiveMessageSize { get; init; } = 16 * 1024 * 1024;

    /// <summary>Gets or sets whether disconnects trigger reconnection. The default is true.</summary>
    public bool ReconnectEnabled { get; init; } = true;

    /// <summary>Gets or sets the initial exponential reconnect delay. The default is one second.</summary>
    public TimeSpan InitialReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Gets or sets the maximum exponential reconnect delay before jitter. The default is 30 seconds.</summary>
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets how long a connection must remain open before its reconnect backoff resets. The default is one minute.
    /// </summary>
    public TimeSpan StableConnectionResetDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>An optional observer for malformed messages and subscriber callback failures.</summary>
    public Action<Exception>? ErrorObserver { get; init; }
}
