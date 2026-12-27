using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;
using QQBot.Core.Protocol;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Network;

public sealed class SsoRejectedException : InvalidOperationException
{
    public SsoRejectedException(string command, int code)
        : base($"QQ SSO rejected command '{command}' with code {code}.")
    {
        Command = command;
        Code = code;
    }

    public string Command { get; }
    public int Code { get; }
}

/// <summary>Login-only SSO API used by WtLoginClient; no account persistence is performed here.</summary>
public interface ISsoTransport : IAsyncDisposable
{
    bool IsConnected { get; }
    DateTimeOffset LastActivityUtc { get; }
    uint Sequence { get; set; }
    ulong Uin { get; set; }
    byte[] Tgt { get; set; }
    byte[] D2 { get; set; }
    byte[] D2Key { get; set; }
    byte[] Ksid { get; set; }
    byte[] SessionId { get; set; }
    bool Authenticated { get; set; }
    uint NextSequence();
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task<SsoReply> SendRequestAsync(string command, byte[] body, uint loginType, bool sign, CancellationToken cancellationToken = default);
    Task<SsoReply> SendRequestWithSeqAsync(uint sequence, string command, byte[] body, uint loginType, bool sign, CancellationToken cancellationToken = default, bool forceEmptyCrypt = false);
    Task SendRawAsync(byte[] packet, CancellationToken cancellationToken = default);
    void StartHeartbeat();
    void StopHeartbeat();
    void ForceDisconnect(Exception exception);
    event Action<SsoReply>? PushReceived;
    event Action<Exception>? Disconnected;
}

/// <summary>
/// One TCP connection and one receive loop. Requests are bounded and matched by both sequence
/// and command. Cancellation/timeout removes only the request; it never turns into login success
/// and does not close a healthy connection.
/// </summary>
public sealed class SsoTransport : ISsoTransport, IQqRawTransport
{
    public const string DefaultHost = "msfwifi.3g.qq.com";
    public const int DefaultPort = 8080;
    private const int MaximumPendingRequests = 128;
    private const int PushCapacity = 256;

    private sealed record PendingRequest(string Command, TaskCompletionSource<SsoReply> Completion);
    private sealed record Connection(TcpClient Client, NetworkStream Stream, CancellationTokenSource Lifetime);

    private readonly string _host;
    private readonly int _port;
    private readonly IQqCrypto _crypto;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<uint, PendingRequest> _pending = new();
    private readonly Channel<QqRawPacket> _receive = Channel.CreateBounded<QqRawPacket>(new BoundedChannelOptions(PushCapacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = false,
        SingleWriter = true
    });

    private Connection? _connection;
    private Task _receiveTask = Task.CompletedTask;
    private Task? _heartbeatTask;
    private CancellationTokenSource? _heartbeatLifetime;
    private int _sequence = 10000;
    private int _disconnectRaised;
    private bool _disposed;

    public SsoTransport(IQqCrypto crypto, string host = DefaultHost, int port = DefaultPort, TimeProvider? timeProvider = null)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _host = string.IsNullOrWhiteSpace(host) ? throw new ArgumentException("SSO host is required.", nameof(host)) : host;
        if (port is <= 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _port = port;
        _timeProvider = timeProvider ?? TimeProvider.System;
        State = TransportConnectionState.Disconnected;
    }

    public bool IsConnected => _connection is not null;
    public DateTimeOffset LastActivityUtc { get; private set; }
    public uint Sequence
    {
        get => unchecked((uint)Volatile.Read(ref _sequence));
        set => Volatile.Write(ref _sequence, unchecked((int)(value == 0 ? 1 : value & 0x7FFFFFFF)));
    }
    public ulong Uin { get; set; }
    public byte[] Tgt { get; set; } = [];
    public byte[] D2 { get; set; } = [];
    public byte[] D2Key { get; set; } = new byte[16];
    public byte[] Ksid { get; set; } = [];
    public byte[] SessionId { get; set; } = new byte[4];
    public bool Authenticated { get; set; }
    public TransportConnectionState State { get; private set; }
    public ChannelReader<QqRawPacket> Receive => _receive.Reader;
    public event Action<SsoReply>? PushReceived;
    public event Action<Exception>? Disconnected;

    public uint NextSequence()
    {
        while (true)
        {
            int previous = Volatile.Read(ref _sequence);
            int next = previous >= 0x7FFFFFFF ? 1 : previous + 1;
            if (Interlocked.CompareExchange(ref _sequence, next, previous) == previous)
                return (uint)next;
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsConnected) return;
        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsConnected) return;
            State = TransportConnectionState.Connecting;
            var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await client.ConnectAsync(_host, _port, timeout.Token).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                var lifetime = new CancellationTokenSource();
                var connection = new Connection(client, stream, lifetime);
                _connection = connection;
                LastActivityUtc = _timeProvider.GetUtcNow();
                Interlocked.Exchange(ref _disconnectRaised, 0);
                State = TransportConnectionState.Connected;
                _receiveTask = Task.Run(() => ReceiveLoopAsync(connection), CancellationToken.None);
            }
            catch
            {
                client.Dispose();
                State = TransportConnectionState.Faulted;
                throw;
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public Task<SsoReply> SendRequestAsync(string command, byte[] body, uint loginType, bool sign, CancellationToken cancellationToken = default)
        => SendRequestWithSeqAsync(NextSequence(), command, body, loginType, sign, cancellationToken);

    public async Task<SsoReply> SendRequestWithSeqAsync(
        uint sequence, string command, byte[] body, uint loginType, bool sign,
        CancellationToken cancellationToken = default, bool forceEmptyCrypt = false)
    {
        if (sequence == 0) throw new ArgumentOutOfRangeException(nameof(sequence));
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(body);
        ObjectDisposedException.ThrowIf(_disposed, this);
        Connection connection = _connection ?? throw new InvalidOperationException("SSO is not connected.");

        var completion = new TaskCompletionSource<SsoReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingRequest(command, completion);
        if (_pending.Count >= MaximumPendingRequests || !_pending.TryAdd(sequence, pending))
            throw new InvalidOperationException("SSO request queue is full or the sequence is already pending.");

        try
        {
            byte[] packet = await SsoPacketCodec.EncodeAsync(sequence, command, body, loginType, sign,
                forceEmptyCrypt, CreateState(), _crypto, cancellationToken).ConfigureAwait(false);
            await SendPacketOnConnectionAsync(connection, packet, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var registration = timeout.Token.Register(() => completion.TrySetCanceled(timeout.Token));
            SsoReply reply = await completion.Task.ConfigureAwait(false);
            if (reply.SsoReturn != 0)
                throw new SsoRejectedException(reply.Command, reply.SsoReturn);
            return reply;
        }
        finally
        {
            _pending.TryRemove(new KeyValuePair<uint, PendingRequest>(sequence, pending));
        }
    }

    public async Task SendRawAsync(byte[] packet, CancellationToken cancellationToken = default)
    {
        Connection connection = _connection ?? throw new InvalidOperationException("SSO is not connected.");
        await SendPacketOnConnectionAsync(connection, packet, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendPacketOnConnectionAsync(Connection connection, byte[] packet, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_connection, connection))
                throw new IOException("SSO connection changed while sending.");
            await connection.Stream.WriteAsync(packet, cancellationToken).ConfigureAwait(false);
            await connection.Stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            LastActivityUtc = _timeProvider.GetUtcNow();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            ForceDisconnect(exception);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(Connection connection)
    {
        try
        {
            while (!connection.Lifetime.IsCancellationRequested)
            {
                byte[] lengthBytes = new byte[4];
                await ReadExactAsync(connection.Stream, lengthBytes, cancellationToken: connection.Lifetime.Token).ConfigureAwait(false);
                uint length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
                if (length is < 15 or > SsoPacketCodec.MaximumFrameBytes)
                    throw new InvalidDataException("Invalid SSO frame length.");
                byte[] frame = new byte[length];
                lengthBytes.CopyTo(frame, 0);
                await ReadExactAsync(connection.Stream, frame.AsMemory(4), cancellationToken: connection.Lifetime.Token).ConfigureAwait(false);
                LastActivityUtc = _timeProvider.GetUtcNow();

                SsoReply reply = SsoPacketCodec.Decode(frame, crypt => crypt == 1
                    ? _crypto.TeaDecrypt(D2Key, GetEncryptedPayload(frame))
                    : _crypto.TeaDecrypt(new byte[16], GetEncryptedPayload(frame)));
                if (reply.SessionId.Length == 4)
                    SessionId = (byte[])reply.SessionId.Clone();

                if (OfflinePushParser.IsOfflineCommand(reply.Command))
                {
                    var expired = new QqSessionExpiredException(reply.Command, OfflinePushParser.ExtractReason(reply.Body));
                    _ = _receive.Writer.TryWrite(new QqRawPacket(QqRawPacketKind.Push, reply.Sequence,
                        reply.Command, reply.Body, reply.Compression == 1, reply.SessionId));
                    ForceDisconnect(expired);
                    return;
                }

                if (_pending.TryGetValue(reply.Sequence, out PendingRequest? pending) &&
                    string.Equals(pending.Command, reply.Command, StringComparison.Ordinal) &&
                    _pending.TryRemove(new KeyValuePair<uint, PendingRequest>(reply.Sequence, pending)))
                {
                    pending.Completion.TrySetResult(reply);
                }
                else
                {
                    try { PushReceived?.Invoke(reply); }
                    catch (Exception) { /* Observer failures must not kill the receive loop. */ }
                    if (!_receive.Writer.TryWrite(new QqRawPacket(QqRawPacketKind.Push, reply.Sequence,
                            reply.Command, reply.Body, reply.Compression == 1, reply.SessionId)))
                        throw new InvalidDataException("SSO push queue is full; disconnecting instead of dropping protocol frames.");
                }
            }
        }
        catch (OperationCanceledException) when (connection.Lifetime.IsCancellationRequested)
        {
            // Normal local shutdown.
        }
        catch (Exception exception)
        {
            if (!connection.Lifetime.IsCancellationRequested && ReferenceEquals(_connection, connection))
                ForceDisconnect(exception);
        }
    }

    private static byte[] GetEncryptedPayload(byte[] frame)
    {
        var reader = new ByteReader(frame);
        reader.Skip(4 + 4 + 1 + 1);
        _ = reader.Long();
        return reader.Take(reader.Remaining);
    }

    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read <= 0) throw new EndOfStreamException("QQ SSO server closed the connection.");
            offset += read;
        }
    }

    public void StartHeartbeat()
    {
        StopHeartbeat();
        if (!Authenticated || !IsConnected) return;
        var lifetime = new CancellationTokenSource();
        _heartbeatLifetime = lifetime;
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(lifetime.Token));
    }

    public void StopHeartbeat()
    {
        var lifetime = _heartbeatLifetime;
        _heartbeatLifetime = null;
        _heartbeatTask = null;
        lifetime?.Cancel();
    }

    private async Task HeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!Authenticated || !IsConnected) return;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await SendRequestAsync("Heartbeat.Alive", [], 2, false, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested && Authenticated)
                ForceDisconnect(exception);
        }
    }

    public void ForceDisconnect(Exception exception)
    {
        Connection? connection = Interlocked.Exchange(ref _connection, null);
        if (connection is null) return;
        StopHeartbeat();
        connection.Lifetime.Cancel();
        connection.Stream.Dispose();
        connection.Client.Dispose();
        FailAllPending(exception);
        State = TransportConnectionState.Faulted;
        if (Interlocked.Exchange(ref _disconnectRaised, 1) == 0)
        {
            try { Disconnected?.Invoke(exception); }
            catch (Exception) { /* Observer failures must not mask the transport error. */ }
        }
    }

    private void FailAllPending(Exception exception)
    {
        foreach (var pair in _pending)
            if (_pending.TryRemove(pair))
                pair.Value.Completion.TrySetException(exception);
    }

    public Task<QqRawPacket> RequestAsync(QqRawPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Kind != QqRawPacketKind.Request)
            throw new ArgumentException("Only request packets can be sent through RequestAsync.", nameof(packet));
        return RequestCoreAsync(packet, cancellationToken);
    }

    private async Task<QqRawPacket> RequestCoreAsync(QqRawPacket packet, CancellationToken cancellationToken)
    {
        uint sequence = packet.Sequence == 0 ? NextSequence() : packet.Sequence;
        SsoReply reply = await SendRequestWithSeqAsync(sequence, packet.Command, packet.Body.ToArray(), 0, false,
            cancellationToken).ConfigureAwait(false);
        return new QqRawPacket(QqRawPacketKind.Response, reply.Sequence, reply.Command, reply.Body,
            reply.Compression == 1, reply.SessionId);
    }

    public async Task SendAsync(QqRawPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Kind != QqRawPacketKind.Request)
            throw new ArgumentException("Only request packets can be sent through SendAsync.", nameof(packet));
        Connection connection = _connection ?? throw new InvalidOperationException("SSO is not connected.");
        byte[] encoded = await SsoPacketCodec.EncodeAsync(packet.Sequence == 0 ? NextSequence() : packet.Sequence,
            packet.Command, packet.Body.ToArray(), 0, false, false, CreateState(), _crypto, cancellationToken).ConfigureAwait(false);
        await SendPacketOnConnectionAsync(connection, encoded, cancellationToken).ConfigureAwait(false);
    }

    public void CancelRequest(uint sequence)
    {
        if (_pending.TryRemove(sequence, out PendingRequest? pending))
            pending.Completion.TrySetCanceled();
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_connection is null) return;
        ForceDisconnect(new ObjectDisposedException(nameof(SsoTransport)));
        await _receiveTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Task? heartbeat = _heartbeatTask;
        ForceDisconnect(new ObjectDisposedException(nameof(SsoTransport)));
        await _receiveTask.ConfigureAwait(false);
        if (heartbeat is not null) await heartbeat.ConfigureAwait(false);
        _receive.Writer.TryComplete();
        _connectGate.Dispose();
        _writeLock.Dispose();
    }

    private SsoPacketState CreateState() => new()
    {
        Uin = Uin,
        Guid = _crypto.Guid,
        Tgt = Tgt,
        D2 = D2,
        D2Key = D2Key,
        Ksid = Ksid,
        SessionId = SessionId,
        Authenticated = Authenticated
    };
}
