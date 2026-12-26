using QQBot.Protocol.Messaging;
using QQBot.Protocol.Sync;
using Xunit;

namespace QQBot.Protocol.Tests;

public sealed class TimelineTests
{
    private static void Upgrade(ProtocolMessage old, ProtocolMessage incoming)
    {
        if (incoming.ImageItems is not null) old.SetImages(incoming.ImageItems);
    }

    [Fact]
    public void MergeOrdersDeduplicatesAndUpgradesImagesWithoutReplacingBubble()
    {
        var timeline = new MessageTimeline();
        var list = new List<ProtocolMessage>();
        var time = DateTimeOffset.FromUnixTimeSeconds(1000);
        var a = new ProtocolMessage { Id = "a", InGroup = true, Time = time };
        a.SetImages(new[] { new ProtocolMessageImage { ImageUri = "https://example.org/one" } });
        var b = new ProtocolMessage { Id = "b", InGroup = true, Time = time };
        Assert.True(timeline.Merge(list, a, 22, 1, Upgrade));
        Assert.True(timeline.Merge(list, b, 21, 2, Upgrade));
        Assert.Same(b, list[0]);
        var replay = new ProtocolMessage { Id = "history", InGroup = true, Time = time };
        replay.SetImages(new[]
        {
            new ProtocolMessageImage { ImageUri = "https://example.org/one" },
            new ProtocolMessageImage { ImageUri = "https://example.org/two" }
        });
        Assert.False(timeline.Merge(list, replay, 22, 0, Upgrade));
        Assert.Equal(2, list.Count);
        Assert.Equal(2, a.ImageItems!.Count);
        Assert.Equal("a", a.ImageItems[1].Id);
    }

    [Fact]
    public void ServerEchoMovesPendingMessageAndPrivateWindowIsBounded()
    {
        var timeline = new MessageTimeline();
        var list = new List<ProtocolMessage>();
        var time = DateTimeOffset.FromUnixTimeSeconds(1000);
        var sent = new ProtocolMessage { Id = "s-1", InGroup = true, Time = time };
        timeline.Merge(list, sent, 0, 123, Upgrade);
        var echo = new ProtocolMessage { Id = "echo", InGroup = true, Time = time };
        Assert.False(timeline.Merge(list, echo, 23, 123, Upgrade));
        Assert.Same(sent, list[0]);
        list.Clear();
        var first = new ProtocolMessage { Id = "p1", SenderId = "1", Time = time };
        var other = new ProtocolMessage { Id = "p2", SenderId = "2", Time = time };
        var late = new ProtocolMessage { Id = "p3", SenderId = "1", Time = time.AddSeconds(11) };
        timeline.Merge(list, first, 1, 3, Upgrade);
        Assert.True(timeline.Merge(list, other, 1, 3, Upgrade));
        Assert.Same(first, list[0]);
        Assert.True(timeline.Merge(list, late, 1, 3, Upgrade));
    }
}
