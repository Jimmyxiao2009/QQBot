using System.Text;
using QQBot.Protocol.Messaging;
using QQBot.Protocol.Sync;
using QQBot.Protocol.Wire;
using Xunit;

namespace QQBot.Protocol.Tests;

public sealed class WireTests
{
    [Fact]
    public void ProtobufRoundTripsScalarsAndLengthDelimitedFields()
    {
        var w = new PbWriter();
        w.Uint(1, 300);
        w.String(2, "你好");
        w.Bytes(3, new byte[] { 1, 2, 3 });
        byte[] data = w.ToArray();
        Assert.Equal(300UL, PbReader.GetUint(data, 1));
        Assert.Equal("你好", PbReader.GetString(data, 2));
        Assert.Equal(new byte[] { 1, 2, 3 }, PbReader.GetBytes(data, 3));
        Assert.False(PbReader.Find(data, 99, out _));
        Assert.Throws<InvalidDataException>(() => PbReader.GetUint(new byte[] { 0 }, 1));
        Assert.Throws<InvalidDataException>(() => PbReader.GetUint(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80 }, 1));
    }

    [Fact]
    public void JceRequestEnvelopeExtractsOriginalBody()
    {
        var body = new JceWriter();
        body.Int(5, 187);
        byte[] packet = JceWriter.BuildRequestDataV3(3, "MessageSvc", "PushNotify", "req", body.ToArray());
        JceReader.ExtractPayload(packet, "req");
        Assert.Equal(187, JceReader.Find(JceReader.ExtractPayload(packet, "req")!, 5, out var field) ? field.IntValue : 0);
        Assert.Throws<InvalidDataException>(() => JceReader.ExtractPayload(packet, "missing"));
        Assert.Throws<InvalidDataException>(() => JceReader.ExtractPayload(new byte[] { 0x0a }, "req"));
    }

    [Fact]
    public void ByteAndTlvLengthsAreBigEndian()
    {
        var w = new ByteWriter();
        w.U16(0x1234);
        w.U32(0x01020304);
        w.Tlv(7, new byte[] { 0xAA, 0xBB });
        byte[] bytes = w.ToArray();
        Assert.Equal(new byte[] { 0x12, 0x34, 1, 2, 3, 4, 0, 7, 0, 2, 0xAA, 0xBB }, bytes);
        Assert.True(ByteReader.FindTlv(bytes[6..], 7, out var value));
        Assert.Equal(new byte[] { 0xAA, 0xBB }, value);
        var reader = new ByteReader(bytes, 2, 4);
        Assert.Equal(0x01020304u, reader.U32());
        Assert.True(reader.Eof);
        Assert.Throws<EndOfStreamException>(() => reader.U8());
        Assert.Throws<EndOfStreamException>(() => reader.U16());
        Assert.Throws<EndOfStreamException>(() => reader.U32());
        Assert.Throws<EndOfStreamException>(() => reader.U64());
    }

    [Fact]
    public void EveryFaceEncodesItsOriginalId()
    {
        foreach (var face in Faces.All)
        {
            Assert.Same(face, Faces.Find(face.Name));
            Assert.Same(face, Faces.FindById(face.Id));
            var packet = new PbWriter();
            FaceCodec.Append(packet, 2, face);
            byte[] elem = PbReader.GetBytes(packet.ToArray(), 2)!;
            byte[] body = PbReader.GetBytes(elem, face.Id <= 255 ? 2u : 53u)!;
            if (face.Id > 255)
            {
                Assert.Equal(33UL, PbReader.GetUint(body, 1));
                body = PbReader.GetBytes(body, 2)!;
            }
            Assert.Equal((ulong)face.Id, PbReader.GetUint(body, 1, 999));
        }
        Assert.Equal("[捂脸]", Faces.GetToken(264));
        Assert.Equal(271, Faces.Find("吃瓜")!.Id);
        Assert.Equal(1, Faces.BackspaceStart("a😂", 3));
    }

    [Fact]
    public void MessageParserPreservesTextFaceAndIdentityRules()
    {
        var rich = new PbWriter();
        rich.Bytes(2, elem =>
        {
            elem.Bytes(1, text => text.String(1, "hello"));
            elem.Bytes(2, face => face.Uint(1, 264));
        });
        var body = new PbWriter();
        body.Bytes(1, rich.ToArray());
        var head = new PbWriter();
        head.Uint(1, 12345);
        head.Uint(2, 999);
        head.Uint(3, 82);
        head.Uint(5, 77);
        head.Uint(6, 1000);
        head.Bytes(9, group => { group.Uint(1, 888); group.String(4, "sender"); });
        var packet = new PbWriter();
        packet.Bytes(1, head.ToArray());
        packet.Bytes(3, body.ToArray());
        var parser = new ProtocolMessageParser(999);
        Assert.True(parser.TryParse(packet.ToArray(), false, out var msg, out var target, out var seq, out _));
        Assert.Equal("hello[捂脸]", msg!.Text);
        Assert.Equal("g-888-77", msg.Id);
        Assert.Equal("888", target!.PeerId);
        Assert.Equal(77u, seq);
    }

    [Fact]
    public void UrlTransformsArePureAndRejectControlCharacters()
    {
        const string url = "https://multimedia.nt.qq.com.cn/download?fileid=AbC";
        Assert.True(ImageAddress.IsNtDownloadUrl(url));
        Assert.False(ImageAddress.IsNtDownloadUrl("https://example.org/?p=" + url));
        Assert.False(ImageAddress.IsValidUrl(url + "\n"));
        Assert.Equal(url, ImageAddress.NormalizeCacheKey(url + "&rkey=old&rf=1"));
        Assert.NotEqual(url, ImageAddress.NormalizeCacheKey(url.ToLowerInvariant()));
        Assert.Equal("new", ImageUrl.NormalizeRKeyValue("&rkey=new&x=1"));
        string refreshed = ImageUrl.RefreshNtImageUrl(url + "&rkey=old", "fresh");
        Assert.Equal(url + "&rkey=fresh", refreshed);
        Assert.Equal(url, ImageAddress.NormalizeCacheKey(refreshed));
        Assert.Equal("https://example.org?a=1&b=2", ImageUrl.AppendQuery("https://example.org", "?a=1&b=2"));
    }
}
