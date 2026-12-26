using System.Buffers;
using System.IO.Compression;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Network;

public sealed record SsoReply(
    uint Sequence,
    int SsoReturn,
    uint Compression,
    string Command,
    byte[] SessionId,
    byte[] Body);

/// <summary>Exact SSO packet layout from QQWP, with strict bounded decoding.</summary>
public static class SsoPacketCodec
{
    public const int MaximumFrameBytes = 1024 * 1024;
    public const int MaximumBodyBytes = 1024 * 1024;
    private static readonly byte[] ZeroKey = new byte[16];
    private static readonly byte[] DummyHeader = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0];

    public static async Task<byte[]> EncodeAsync(
        uint sequence,
        string command,
        byte[] body,
        uint loginType,
        bool sign,
        bool forceEmptyCrypt,
        SsoPacketState state,
        IQqCrypto crypto,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(crypto);
        if (state.Guid.Length != 16)
            throw new InvalidDataException("Device GUID must contain exactly 16 bytes.");

        byte[]? reserve = sign
            ? await crypto.BuildReserveAsync(state.Uin, body, cancellationToken).ConfigureAwait(false)
            : null;
        cancellationToken.ThrowIfCancellationRequested();

        var inner = new ByteWriter();
        inner.U32(0);
        if (loginType != 0)
        {
            inner.U32(sequence);
            inner.U32(QqProfile.SubAppId);
            inner.U32(QqProfile.SubAppId);
            inner.Bytes(DummyHeader);
            inner.Long(state.Tgt);
        }
        inner.LongAscii(command);
        inner.Long(state.SessionId);
        if (loginType != 0)
        {
            inner.LongAscii(QqProfile.DeviceIdHex(state.Guid));
            inner.U32(4);
            inner.U16(checked((ushort)(state.Ksid.Length + 2)));
            inner.Bytes(state.Ksid);
        }
        if (reserve is not null)
            inner.Long(reserve);
        inner.U32(4);

        byte[] plainHeader = inner.ToArray();
        WriteU32(plainHeader, 0, (uint)plainHeader.Length);
        var plainFull = new ByteWriter();
        plainFull.Bytes(plainHeader);
        plainFull.Long(body);

        uint crypt = loginType == 2
            ? 0u
            : forceEmptyCrypt || !state.Authenticated || state.D2.Length == 0
                ? 2u
                : 1u;
        byte[] encrypted = crypt switch
        {
            0 => plainFull.ToArray(),
            1 => crypto.TeaEncrypt(state.D2Key, plainFull.ToArray()),
            2 => crypto.TeaEncrypt(ZeroKey, plainFull.ToArray()),
            _ => throw new InvalidDataException("Unsupported SSO crypt mode.")
        };

        var packet = new ByteWriter();
        packet.U32(0);
        packet.U32(loginType != 0 ? 10u : 11u);
        packet.U8((byte)crypt);
        if (loginType != 0)
            packet.Long(crypt == 1 ? state.D2 : []);
        else
            packet.U32(sequence);
        packet.U8(0);
        packet.LongAscii(state.Uin.ToString(System.Globalization.CultureInfo.InvariantCulture));
        packet.Bytes(encrypted);
        byte[] result = packet.ToArray();
        WriteU32(result, 0, (uint)result.Length);
        return result;
    }

    public static SsoReply Decode(byte[] frame, SsoDecrypt decrypt, int maximumBodyBytes = MaximumBodyBytes)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(decrypt);
        if (frame.Length < 15 || frame.Length > MaximumFrameBytes)
            throw new InvalidDataException("Invalid SSO frame length.");

        var reader = new ByteReader(frame);
        uint total = reader.U32();
        if (total != frame.Length)
            throw new InvalidDataException("SSO frame length does not match its prefix.");
        uint type = reader.U32();
        if (type is not (10 or 11))
            throw new InvalidDataException("Unsupported SSO packet type.");
        byte crypt = reader.U8();
        if (reader.U8() != 0)
            throw new InvalidDataException("Unsupported SSO packet flag.");
        _ = reader.Long();
        byte[] encrypted = reader.Take(reader.Remaining);

        byte[] plain = crypt switch
        {
            0 => encrypted,
            1 => decrypt(1),
            2 => decrypt(2),
            _ => throw new InvalidDataException("Unsupported SSO crypt mode.")
        };
        if (plain.Length < 16)
            throw new InvalidDataException("SSO plaintext is too short.");

        var header = new ByteReader(plain);
        uint headerLength = header.U32();
        if (headerLength < 16 || headerLength > plain.Length)
            throw new InvalidDataException("Invalid SSO header length.");
        uint sequence = header.U32();
        int returnCode = unchecked((int)header.U32());
        _ = header.Long();
        string command = ProtocolAscii.GetString(header.Long());
        byte[] sessionId = header.Long();
        uint compression = header.U32();
        if (header.Position > headerLength)
            throw new InvalidDataException("SSO header fields exceed the declared header.");

        var payloadReader = new ByteReader(plain, (int)headerLength, plain.Length - (int)headerLength);
        byte[] payload = payloadReader.Long();
        if (payloadReader.Remaining != 0)
            throw new InvalidDataException("Unexpected trailing SSO payload bytes.");
        if (compression == 1)
            payload = DecompressZlib(payload, maximumBodyBytes);
        else if (compression != 0)
            throw new InvalidDataException("Unsupported SSO compression mode.");
        if (payload.Length > maximumBodyBytes)
            throw new InvalidDataException("SSO body exceeds the configured limit.");

        return new SsoReply(sequence, returnCode, compression, command, sessionId, payload);
    }

    private static byte[] DecompressZlib(byte[] data, int maximumBodyBytes)
    {
        if (data.Length < 2)
            return data;
        int offset = data[0] == 0x78 ? 2 : 0;
        using var input = new MemoryStream(data, offset, data.Length - offset, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (true)
            {
                int read = deflate.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                if (output.Length + read > maximumBodyBytes)
                    throw new InvalidDataException("Decompressed SSO body exceeds the configured limit.");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static void WriteU32(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    public delegate byte[] SsoDecrypt(byte cryptMode);
}

public sealed class SsoPacketState
{
    public ulong Uin { get; set; }
    public required byte[] Guid { get; set; }
    public byte[] Tgt { get; set; } = [];
    public byte[] D2 { get; set; } = [];
    public byte[] D2Key { get; set; } = new byte[16];
    public byte[] Ksid { get; set; } = [];
    public byte[] SessionId { get; set; } = new byte[4];
    public bool Authenticated { get; set; }
}
