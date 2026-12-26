using System.Text.Json;

namespace QQBot.Desktop.Infrastructure;

/// <summary>
/// The spelling is part of the requested desktop integration boundary. Implementations never return secrets.
/// </summary>
public interface IMangementClient : IAsyncDisposable
{
    ManagementConnectionState ConnectionState { get; }
    Uri? Endpoint { get; }
    event EventHandler<ManagementConnectionEventArgs>? ConnectionStateChanged;
    event EventHandler<ManagementNotificationEventArgs>? NotificationReceived;

    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    Task<JsonElement> SendAsync(string method, object? parameters = null, CancellationToken cancellationToken = default);
}

public enum ManagementConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Faulted,
}

public sealed class ManagementConnectionEventArgs(ManagementConnectionState state, string? message = null) : EventArgs
{
    public ManagementConnectionState State { get; } = state;
    public string? Message { get; } = message;
}

public sealed class ManagementNotificationEventArgs(string method, JsonElement payload) : EventArgs
{
    public string Method { get; } = method;
    public JsonElement Payload { get; } = payload;
}

public sealed class ManagementRpcException(string method, string code, string message) : Exception(message)
{
    public string Method { get; } = method;
    public string Code { get; } = code;
}

public sealed record ManagementRequest(string Id, string Method, object? Params);
