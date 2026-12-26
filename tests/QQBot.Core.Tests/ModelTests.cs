using System.Text.Json;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.State;

namespace QQBot.Core.Tests;

public class ModelTests
{
    [Fact]
    public void SegmentsPreserveOrderAndPlainText()
    {
        var media = new MediaReference("media-1", "a.png", "image/png", 42, null, null);
        var segments = new MessageSegment[]
        {
            MessageSegment.Text("before"),
            MessageSegment.Face("1"),
            MessageSegment.At("123", "name"),
            MessageSegment.Image(media, true),
            MessageSegment.Reply("99"),
            MessageSegment.Record(media),
            MessageSegment.Video(media),
            MessageSegment.Poke(123),
            MessageSegment.Forward("forward-1"),
            MessageSegment.Node("node-1"),
            MessageSegment.Json(JsonDocument.Parse("{\"a\":1}").RootElement),
            MessageSegment.Xml("<tag/>")
        };
        var message = new ChatMessage(AccountId.Create("qq-1"), ChatId.Group("123"), "123", DateTimeOffset.UtcNow) { Segments = segments };
        Assert.Equal(segments, message.Segments);
        Assert.Equal(MessageSegmentKind.Text, message.Segments[0].Kind);
        Assert.Equal(MessageSegmentKind.Xml, message.Segments[^1].Kind);
        Assert.Equal("before", message.PlainText);
        segments[0] = MessageSegment.Text("mutated");
        Assert.IsType<TextSegment>(message.Segments[0]);
        Assert.Equal("before", message.PlainText);
    }

    [Fact]
    public void FactoryRejectsInvalidSegmentValues()
    {
        Assert.Throws<ArgumentNullException>(() => MessageSegment.Text(null!));
        Assert.Throws<ArgumentException>(() => MessageSegment.Face(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => MessageSegment.Poke(0));
        Assert.Throws<ArgumentException>(() => MessageSegment.Json(default));
    }

    [Fact]
    public void MessageEventsEnforceAccountAndDeliveryIsolation()
    {
        var message = new ChatMessage(AccountId.Create("qq-1"), ChatId.Private("123"), "123", DateTimeOffset.UtcNow)
        {
            DeliveryKind = DeliveryKind.Historical
        };
        var historical = MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow, "stable-history-key");
        Assert.Equal(DeliveryKind.Historical, historical.DeliveryKind);
        Assert.Equal("stable-history-key", historical.EventKey);
        Assert.Throws<ArgumentException>(() => new MessageBotEvent(AccountId.Create("qq-2"), "other", message, DateTimeOffset.UtcNow, DeliveryKind.Historical));
        Assert.Throws<ArgumentException>(() => new MessageBotEvent(message.AccountId, "other", message, DateTimeOffset.UtcNow, DeliveryKind.Realtime));
    }

    [Fact]
    public void MessageRejectsForeignProtocolKeyEvenWhenCopied()
    {
        var message = new ChatMessage(AccountId.Create("qq-1"), ChatId.Private("123"), "123", DateTimeOffset.UtcNow);
        var foreignKey = new ProtocolMessageKey(AccountId.Create("qq-2"), PeerKind.Private, "123", 1, 1, 1);
        Assert.Throws<ArgumentException>(() => message with { ProtocolKey = foreignKey });
        Assert.Throws<ArgumentOutOfRangeException>(() => message with { DeliveryKind = (DeliveryKind)999 });
    }

    [Fact]
    public void LoginSessionNeverPrintsSecrets()
    {
        const string secret = "super-secret-token";
        var session = new LoginSession(AccountId.Create("qq-1"), LoginStage.Online, new SecretValue(secret));
        Assert.DoesNotContain(secret, session.ToString());
        Assert.DoesNotContain(secret, new SecretValue(secret).ToString());
        Assert.Contains("[redacted]", session.ToString());
        Assert.Equal(secret, session.AuthToken!.Extract());
    }

    [Fact]
    public void PageRejectsMessagesFromAnotherAccount()
    {
        var account = AccountId.Create("qq-1");
        var chat = ChatId.Private("123");
        var foreign = new ChatMessage(AccountId.Create("qq-2"), chat, "123", DateTimeOffset.UtcNow);
        Assert.Throws<ArgumentException>(() => new MessagePage(account, chat) { Messages = [foreign] });
    }

    [Fact]
    public void MediaRejectsNegativeSizeAndControlCharacters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaReference("id", "a", "image/png", -1, null, null));
        Assert.Throws<ArgumentException>(() => new MediaReference("id\n", "a", "image/png", 0, null, null));
    }
}
