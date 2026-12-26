using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using QQBot.Protocol.Network;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Media;

public sealed record HighwayEndpoint(string Host, int Port);

public sealed class HighwayUploadUnknownException : InvalidOperationException
{
    public HighwayUploadUnknownException(long acknowledgedBytes, Exception cause)
        : base($"Highway upload outcome is unknown after {acknowledgedBytes} acknowledged bytes; do not blind-retry without the same operation identity.", cause)
        => AcknowledgedBytes = acknowledgedBytes;

    public long AcknowledgedBytes { get; }
}

/// <summary>
/// Streaming, bounded Highway uploader. Retries reuse the same per-chunk sequence/offset and
/// restart at chunk zero, matching upstream behavior. A failure after some chunks were acknowledged
/// is reported as Unknown rather than a retryable failure; callers must persist an operation id and
/// reconcile before retrying. There is no exactly-once guarantee.
/// </summary>
public sealed class HighwayClient
{
    public const int MaximumUploadBytes = 100 * 1024 * 1024;
    private const int SmallChunkSize = 64 * 1024;
    private const int LargeChunkSize = 128 * 1024;
    private const int MaximumResponseBytes = 128 * 1024;

    private readonly IQqCrypto _crypto;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _chunkTimeout;
    private readonly int _attemptsPerEndpoint;
    private int _sequenceSeed;

    public HighwayClient(IQqCrypto crypto, TimeProvider? timeProvider = null, int attemptsPerEndpoint = 2)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _ = timeProvider ?? TimeProvider.System;
        if (attemptsPerEndpoint is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(attemptsPerEndpoint));
        _attemptsPerEndpoint = attemptsPerEndpoint;
        _connectTimeout = TimeSpan.FromSeconds(15);
        _chunkTimeout = TimeSpan.FromSeconds(30);
        _sequenceSeed = RandomNumberGenerator.GetInt32(1002, int.MaxValue) & 0x7FFFFFFE;
    }

    public async Task UploadAsync(
        Stream content,
        long length,
        ulong uin,
        uint commandId,
        byte[] fileMd5,
        byte[] serviceTicket,
        IReadOnlyList<HighwayEndpoint> endpoints,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null,
        byte[]? extendInfo = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(fileMd5);
        if (fileMd5.Length != 16) throw new ArgumentException("Highway file MD5 must contain 16 bytes.", nameof(fileMd5));
        ArgumentNullException.ThrowIfNull(serviceTicket);
        ArgumentNullException.ThrowIfNull(endpoints);
        if (length is <= 0 or > MaximumUploadBytes)
            throw new ArgumentOutOfRangeException(nameof(length));
        if (!content.CanSeek)
            throw new ArgumentException("Highway retry requires a seekable stream; spool untrusted input first.", nameof(content));
        if (content.Length != length)
            throw new ArgumentException("Declared Highway length must match the seekable stream length.", nameof(length));
        if (endpoints.Count == 0) throw new InvalidOperationException("QQ did not return Highway upload endpoints.");
        foreach (HighwayEndpoint endpoint in endpoints) ValidateEndpoint(endpoint);
        cancellationToken.ThrowIfCancellationRequested();

        uint initialSequence = unchecked((uint)Interlocked.Add(ref _sequenceSeed, 2));
        long acknowledged = 0;
        Exception? lastError = null;
        foreach (HighwayEndpoint endpoint in endpoints)
        {
            for (int attempt = 0; attempt < _attemptsPerEndpoint; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    content.Position = 0;
                    acknowledged = Math.Max(acknowledged, await UploadToEndpointAsync(endpoint, content, length,
                        uin, commandId, fileMd5, serviceTicket, extendInfo, initialSequence,
                        offset => acknowledged = Math.Max(acknowledged, offset), cancellationToken, progress).ConfigureAwait(false));
                    progress?.Report(1.0);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    lastError = exception;
                    if (attempt + 1 < _attemptsPerEndpoint)
                        await Task.Delay(TimeSpan.FromMilliseconds(100 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        if (acknowledged > 0)
            throw new HighwayUploadUnknownException(acknowledged, lastError ?? new IOException("Highway upload failed."));
        throw lastError ?? new IOException("Highway upload failed.");
    }

    private async Task<long> UploadToEndpointAsync(
        HighwayEndpoint endpoint,
        Stream content,
        long length,
        ulong uin,
        uint commandId,
        byte[] fileMd5,
        byte[] serviceTicket,
        byte[]? extendInfo,
        uint initialSequence,
        Action<long> onAcknowledged,
        CancellationToken cancellationToken,
        IProgress<double>? progress)
    {
        IPAddress address = IPAddress.Parse(endpoint.Host);
        using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(_connectTimeout);
        await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), connectTimeout.Token).ConfigureAwait(false);
        using var stream = new NetworkStream(socket, ownsSocket: false);
        int chunkSize = length > 256 * 1024 ? LargeChunkSize : SmallChunkSize;
        byte[] currentTicket = (byte[])serviceTicket.Clone();
        long offset = 0;
        uint sequence = initialSequence;
        double lastReported = 0;
        while (offset < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = checked((int)Math.Min(chunkSize, length - offset));
            byte[] chunk = new byte[count];
            await ReadExactlyAsync(content, chunk, cancellationToken).ConfigureAwait(false);
            if (chunk.Length != count) throw new EndOfStreamException("Highway input ended before its declared length.");
            byte[] chunkMd5 = _crypto.Md5(chunk);

            var head = new PbWriter();
            head.Bytes(1, b =>
            {
                b.Uint(1, 1);
                b.String(2, uin.ToString(CultureInfo.InvariantCulture));
                b.String(3, "PicUp.DataUp");
                b.Uint(4, sequence);
                b.Uint(5, 0);
                b.Uint(6, QqProfile.SubAppId);
                b.Uint(7, 4096);
                b.Uint(8, commandId);
                b.Uint(9, 2052);
            });
            head.Bytes(2, s =>
            {
                s.Uint(1, 0);
                s.Uint(2, (ulong)length);
                s.Uint(3, (ulong)offset);
                s.Uint(4, (ulong)count);
                s.Bytes(6, currentTicket);
                s.Bytes(8, chunkMd5);
                s.Bytes(9, fileMd5);
            });
            if (extendInfo is { Length: > 0 }) head.Bytes(3, extendInfo);
            head.Uint(4, 0);

            byte[] headBytes = head.ToArray();
            var frame = new ByteWriter();
            frame.U8(0x28);
            frame.U32((uint)headBytes.Length);
            frame.U32((uint)count);
            frame.Bytes(headBytes);
            frame.Bytes(chunk);
            frame.U8(0x29);
            byte[] packet = frame.ToArray();

            using var chunkTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            chunkTimeout.CancelAfter(_chunkTimeout);
            await stream.WriteAsync(packet, chunkTimeout.Token).ConfigureAwait(false);
            await stream.FlushAsync(chunkTimeout.Token).ConfigureAwait(false);
            byte[]? nextTicket = await ReadAndCheckResponseAsync(stream, chunkTimeout.Token).ConfigureAwait(false);
            if (nextTicket is { Length: > 0 }) currentTicket = nextTicket;
            offset += count;
            onAcknowledged(offset);
            sequence = unchecked(sequence + 2);
            double reported = (double)offset / length;
            if (reported > lastReported)
            {
                progress?.Report(reported);
                lastReported = reported;
            }
        }
        return offset;
    }

    private static async Task<byte[]?> ReadAndCheckResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[9];
        await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (header[0] != 0x28) throw new InvalidDataException("Invalid Highway response start marker.");
        uint headLength = System.Buffers.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1, 4));
        uint bodyLength = System.Buffers.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(5, 4));
        if (headLength > MaximumResponseBytes || bodyLength > MaximumResponseBytes)
            throw new InvalidDataException("Highway response exceeds the size limit.");
        byte[] head = new byte[headLength];
        await ReadExactlyAsync(stream, head, cancellationToken).ConfigureAwait(false);
        if (bodyLength > 0)
        {
            byte[] discard = new byte[Math.Min(bodyLength, 16 * 1024)];
            long remaining = bodyLength;
            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, discard.Length);
                await ReadExactlyAsync(stream, discard.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                remaining -= count;
            }
        }
        byte[] tail = new byte[1];
        await ReadExactlyAsync(stream, tail, cancellationToken).ConfigureAwait(false);
        if (tail[0] != 0x29) throw new InvalidDataException("Invalid Highway response end marker.");
        uint errorCode = checked((uint)PbReader.GetUint(head, 3));
        if (errorCode != 0) throw new InvalidDataException($"Highway server returned error {errorCode}.");
        byte[]? segment = PbReader.GetBytes(head, 2);
        return segment is null ? null : PbReader.GetBytes(segment, 6);
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read <= 0) throw new EndOfStreamException("Highway server closed the connection.");
            offset += read;
        }
    }

    public static IReadOnlyList<HighwayEndpoint> BuildEndpoints(IReadOnlyList<uint> ips, IReadOnlyList<uint> ports)
    {
        ArgumentNullException.ThrowIfNull(ips);
        ArgumentNullException.ThrowIfNull(ports);
        var result = new List<HighwayEndpoint>();
        int count = Math.Min(ips.Count, ports.Count);
        for (int i = 0; i < count; i++)
        {
            uint ip = ips[i];
            if (ip == 0) continue;
            string littleEndian = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
                ip & 0xFF, (ip >> 8) & 0xFF, (ip >> 16) & 0xFF, (ip >> 24) & 0xFF);
            string bigEndian = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
                (ip >> 24) & 0xFF, (ip >> 16) & 0xFF, (ip >> 8) & 0xFF, ip & 0xFF);
            if (!result.Any(x => x.Host == littleEndian && x.Port == ports[i]))
                result.Add(new HighwayEndpoint(littleEndian, checked((int)ports[i])));
            if (bigEndian != littleEndian && !result.Any(x => x.Host == bigEndian && x.Port == ports[i]))
                result.Add(new HighwayEndpoint(bigEndian, checked((int)ports[i])));
        }
        return result;
    }

    private static void ValidateEndpoint(HighwayEndpoint endpoint)
    {
        if (!IPAddress.TryParse(endpoint.Host, out IPAddress? address) ||
            !SafeHttpUriPolicy.IsPublicAddress(address))
            throw new ArgumentException("Highway endpoints must be public literal IP addresses; DNS names are not accepted.", nameof(endpoints));
        if (endpoint.Port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(endpoints));
    }
}
