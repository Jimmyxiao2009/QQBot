using System.Threading.Channels;

namespace QQBot.Core.Protocol;

/// <summary>Transport-owned packet. Cancellation belongs to each operation, not the connection.</summary>
public sealed record QqTransportPacket(string Payload, string? Sequence = null);

public sealed record QqTransportResponse(string Payload, bool IsSuccess = true, string? ErrorCode = null);

/// <summary>Bounded duplex boundary. Implementations own connection lifetime, never account lifetime.</summary>
public interface IQqTransport : IAsyncDisposable
{
    TransportConnectionState State { get; }
    ChannelReader<QqTransportPacket> Receive { get; }

    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task SendAsync(QqTransportPacket packet, CancellationToken cancellationToken = default);
    Task<QqTransportResponse> RequestAsync(QqTransportPacket packet, CancellationToken cancellationToken = default);
    void CancelRequest(QqTransportPacket packet);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}

public enum TransportConnectionState { Disconnected, Connecting, Connected, Reconnecting, Faulted }
