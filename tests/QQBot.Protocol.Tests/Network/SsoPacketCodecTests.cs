using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using QQBot.Protocol.Network;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Tests.Network;

public sealed class SsoPacketCodecTests
{
    [Fact]
    public async Task LoginPacketPreservesRequestFieldsAndDecodesMatchingResponse()
    {
        var crypto = new TestCrypto();
        var state = new SsoPacketState
        {
            Uin = 123456,
            Guid = crypto.Guid,
            Tgt = [1, 2, 3],
            D2 = [4, 5, 6],
            D2Key = Enumerable.Range(0, 16).Select(static x => (byte)x).ToArray(),
            Ksid = [7, 8],
            SessionId = [9, 10, 11, 12],
            Authenticated = true
        };

        byte[] frame = await SsoPacketCodec.EncodeAsync(42, "wtlogin.login", [0x10, 0x20], 1, true,
            false, state, crypto, CancellationToken.None);

        Assert.Equal((uint)frame.Length, BinaryPrimitives.ReadUInt32BigEndian(frame));
        Assert.Equal(10u, BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4, 4)));
        Assert.Equal(1, frame[8]);

        var outer = new ByteReader(frame);
        outer.Skip(4 + 4 + 1);
        Assert.Equal(state.Tgt, outer.Long());
        Assert.Equal(0, outer.U8());
        Assert.Equal("123456", ProtocolAscii.GetString(outer.Long()));
        byte[] requestPlain = outer.Take(outer.Remaining);
        var requestHeader = new ByteReader(requestPlain);
        uint requestHeaderLength = requestHeader.U32();
        Assert.Equal(42u, requestHeader.U32());
        Assert.Equal(QqProfile.SubAppId, requestHeader.U32());
        Assert.Equal(QqProfile.SubAppId, requestHeader.U32());
        requestHeader.Skip(12);
        Assert.Equal(state.Tgt, requestHeader.Long());
        Assert.Equal("wtlogin.login", ProtocolAscii.GetString(requestHeader.Long()));
        Assert.Equal(state.SessionId, requestHeader.Long());
        var requestPayload = new ByteReader(requestPlain, (int)requestHeaderLength, requestPlain.Length - (int)requestHeaderLength);
        Assert.Equal(new byte[] { 0x10, 0x20 }, requestPayload.Long());
        Assert.Equal(0, requestPayload.Remaining);

        var responseHeader = new ByteWriter();
        responseHeader.U32(0);
        responseHeader.U32(42);
        responseHeader.U32(0);
        responseHeader.Long([]);
        responseHeader.LongAscii("wtlogin.login");
        responseHeader.Long(state.SessionId);
        responseHeader.U32(0);
        byte[] headerBytes = responseHeader.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(headerBytes, (uint)headerBytes.Length);
        var responsePlain = new ByteWriter();
        responsePlain.Bytes(headerBytes);
        responsePlain.Long(new byte[] { 0x10, 0x20 });
        byte[] plain = responsePlain.ToArray();
        var responseFrame = new ByteWriter();
        responseFrame.U32(0);
        responseFrame.U32(10);
        responseFrame.U8(1);
        responseFrame.Long(state.D2);
        responseFrame.U8(0);
        responseFrame.LongAscii("123456");
        responseFrame.Bytes(plain);
        byte[] responseBytes = responseFrame.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(responseBytes, (uint)responseBytes.Length);

        SsoReply reply = SsoPacketCodec.Decode(responseBytes, _ => plain);
        Assert.Equal(42u, reply.Sequence);
        Assert.Equal(0, reply.SsoReturn);
        Assert.Equal("wtlogin.login", reply.Command);
        Assert.Equal(new byte[] { 9, 10, 11, 12 }, reply.SessionId);
        Assert.Equal(new byte[] { 0x10, 0x20 }, reply.Body);
    }

    [Fact]
    public void FrameLengthMismatchIsRejected()
    {
        byte[] frame = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(frame, 31);
        Assert.Throws<InvalidDataException>(() => SsoPacketCodec.Decode(frame, _ => []));
    }

    [Fact]
    public async Task ForceEmptyCryptUsesZeroKeyModeEvenWhenAuthenticated()
    {
        var crypto = new TestCrypto();
        var state = new SsoPacketState
        {
            Guid = crypto.Guid,
            D2 = [1],
            Authenticated = true
        };
        byte[] frame = await SsoPacketCodec.EncodeAsync(1, "wtlogin.exchange_emp", [1], 1, false,
            true, state, crypto, CancellationToken.None);
        Assert.Equal(2, frame[8]);
    }

    [Fact]
    public void DecompressionBombIsBounded()
    {
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(new byte[4096]);
            compressed = output.ToArray();
        }

        var header = new ByteWriter();
        header.U32(0);
        header.U32(7);
        header.U32(0);
        header.Long([]);
        header.LongAscii("Test.Command");
        header.Long([0, 0, 0, 0]);
        header.U32(1);
        byte[] headerBytes = header.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(headerBytes, (uint)headerBytes.Length);
        var plain = new ByteWriter();
        plain.Bytes(headerBytes);
        plain.Long(compressed);
        byte[] payload = plain.ToArray();
        var frame = new ByteWriter();
        frame.U32(0);
        frame.U32(10);
        frame.U8(2);
        frame.U8(0);
        frame.Long([]);
        frame.Bytes(payload);
        byte[] bytes = frame.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);

        Assert.Throws<InvalidDataException>(() => SsoPacketCodec.Decode(bytes, _ => payload, maximumBodyBytes: 1024));
    }

    [Fact]
    public async Task SequenceAllocationIsAtomicAcrossConcurrentCallers()
    {
        await using var transport = new SsoTransport(new TestCrypto());
        var values = new System.Collections.Concurrent.ConcurrentBag<uint>();
        await Task.WhenAll(Enumerable.Range(0, 512).Select(_ => Task.Run(() => values.Add(transport.NextSequence()))));
        Assert.Equal(512, values.Distinct().Count());
        Assert.All(values, static value => Assert.InRange(value, 1u, 0x7FFFFFFFu));
    }

    [Fact]
    public async Task PreCanceledConnectDoesNotOpenSocket()
    {
        await using var transport = new SsoTransport(new TestCrypto());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.ConnectAsync(cancellation.Token));
        Assert.False(transport.IsConnected);
    }
}
