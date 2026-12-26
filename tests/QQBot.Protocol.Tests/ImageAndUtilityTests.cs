using System.Text;
using QQBot.Protocol.Messaging;
using QQBot.Protocol.Wire;
using Xunit;

namespace QQBot.Protocol.Tests;

public sealed class ImageAndUtilityTests
{
    [Fact]
    public void LegacyAndNtImagesPairWhileIntentionalRepeatsRemain()
    {
        var legacy = new PbWriter();
        legacy.String(16, "/group/a");
        legacy.String(14, "/small/a");
        var hash = new byte[16];
        hash[0] = 42;
        legacy.Bytes(13, hash);
        var album = new MessageImages();
        album.AddLegacy(legacy.ToArray(), true);
        var nt = new PbWriter();
        nt.Bytes(1, body => body.Bytes(1, node => node.Bytes(1, meta => meta.Bytes(2, hash))));
        nt.Bytes(1, body =>
        {
            body.Bytes(1, node => node.String(2, "second-id"));
            body.Bytes(2, pic => { pic.String(1, "/download?fileid=B"); pic.String(3, "multimedia.nt.qq.com.cn"); });
        });
        album.AddNt(nt.ToArray(), true);
        var msg = new ProtocolMessage { Id = "test", InGroup = true, GroupId = "111", SenderId = "222" };
        msg.SetImages(album.Build("key"));
        Assert.Equal(2, msg.ImageItems!.Count);
        Assert.Contains("/group/a", msg.ImageUri);
        Assert.Contains("/small/a", msg.ImageFallbackUris![0]);
        Assert.Contains("fileid=B", msg.ImageItems[1].ImageUri);
        Assert.Equal("111", msg.ImageItems[1].GroupId);
        Assert.Equal("222", msg.ImageItems[1].SenderId);
        Assert.NotNull(msg.ImageItems[1].ImageNtIndexNode);
        album.AddLegacy(legacy.ToArray(), true);
        Assert.Equal(3, album.Build("key").Count);
    }

    [Fact]
    public void PrivateAlbumKeepsOrderAndResourceIds()
    {
        var album = new MessageImages();
        foreach (string filename in new[] { "A", "B" })
        {
            var pic = new PbWriter();
            pic.String(15, "/" + filename);
            pic.String(10, filename);
            album.AddLegacy(pic.ToArray(), false);
        }
        var images = album.Build("pm");
        Assert.Equal(2, images.Count);
        Assert.Equal("A", images[0].ImageResId);
        Assert.Equal("B", images[1].ImageResId);
    }

    [Theory]
    [InlineData(new byte[] { 255, 216, 255 }, ".jpg")]
    [InlineData(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, ".png")]
    [InlineData(new byte[] { 66, 77 }, ".bmp")]
    public void PictureFormatUsesMagicBytes(byte[] data, string expected) =>
        Assert.Equal(expected, PictureFormat.Extension(data));

    [Fact]
    public void WeightedCacheUsesLruAndRejectsOversizeEntries()
    {
        var cache = new WeightedCache<string>(8);
        cache.Put("a", "A", 4);
        cache.Put("b", "B", 4);
        Assert.Equal("A", cache.Get("a"));
        cache.Put("c", "C", 4);
        Assert.Equal("A", cache.Get("a"));
        Assert.Null(cache.Get("b"));
        cache.Put("c", "big", 10);
        Assert.Null(cache.Get("c"));
    }

    [Fact]
    public void MentionEditsTrackUtf16Offsets()
    {
        var mentions = new List<ChatMention> { new("123", "@小明", 1) };
        ChatMention.TrackEdit(mentions, "a@小明 ", "abc@小明 ");
        Assert.Equal(3, mentions[0].Start);
        Assert.True(mentions[0].Matches("abc@小明 "));
        ChatMention.TrackEdit(mentions, "abc@小明 ", "abc ");
        Assert.Empty(mentions);
    }

    [Fact]
    public void TimeFormattingRetainsUpstreamUnits()
    {
        Assert.Equal("1 KB", TimeFormat.Size(1024));
        Assert.Equal("1 MB", TimeFormat.Size(1048576));
        Assert.Equal("", TimeFormat.Clock(default));
        var today = new DateTimeOffset(DateTime.Today.AddHours(8).AddMinutes(3));
        Assert.Equal("08:03", TimeFormat.Short(today));
    }
}
