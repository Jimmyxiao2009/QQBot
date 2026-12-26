using QQBot.Host.Configuration;

namespace QQBot.Host.Connections;

/// <summary>One account's unified HTTP+forward-WS listener and independent reverse targets.</summary>
public interface IOneBotConnection
{
    string ConnectionId { get; }
    string AccountId { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    string State { get; }
    string? LastError => null;
    event EventHandler? StateChanged { add { } remove { } }
}
