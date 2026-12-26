using System.Threading.Channels;

namespace QQBot.Core.Protocol;

public enum QqRawPacketKind { Request, Response, Push }

/// <summary>Binary SSO frame boundary. The ToString output never exposes body or session material.</summary>
public sealed class QqRawPacket
{
    public QqRawPacket(QqRawPacketKind kind, uint sequence, string command, ReadOnlyMemory<byte> body, bool isCompressed = false, ReadOnlyMemory<byte> session = default)
    {
        Kind = kind;
        Sequence = sequence;
        Command = command ?? throw new ArgumentNullException(nameof(command));
        Body = body;
        IsCompressed = isCompressed;
        Session = session;
    }

    public QqRawPacketKind Kind { get; }
    public uint Sequence { get; }
    public string Command { get; }
    public ReadOnlyMemory<byte> Body { get; }
    public bool IsCompressed { get; }
    public ReadOnlyMemory<byte> Session { get; }

    public override string ToString() => $"QqRawPacket(Kind={Kind}, Sequence={Sequence}, Command={Command}, Compressed={IsCompressed}, Body={Body.Length}B, Session=[redacted])";
}

/// <summary>Independent raw SSO transport for Protocol adapters. It never owns the QQ account lifetime.</summary>
public interface IQqRawTransport : IAsyncDisposable
{
    TransportConnectionState State { get; }
    ChannelReader<QqRawPacket> Receive { get; }
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task SendAsync(QqRawPacket packet, CancellationToken cancellationToken = default);
    Task<QqRawPacket> RequestAsync(QqRawPacket packet, CancellationToken cancellationToken = default);
    void CancelRequest(uint sequence);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
