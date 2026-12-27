using System.Text.Json;
using System.Threading.Channels;
using QQBot.Transport;
using Xunit;

namespace QQBot.Transport.Tests;

public sealed class EventHubTests
{
    [Fact]
    public async Task EverySubscriberReceivesTheSameEvent()
    {
        await using var source = new TestEventSource();
        await using var hub = new OneBotEventHub(source, capacity: 1);
        var first = hub.Subscribe(2);
        var second = hub.Subscribe(2);

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 7 }));

        using var firstDocument = JsonDocument.Parse((await ReadAsync(first)).GetRawText());
        using var secondDocument = JsonDocument.Parse((await ReadAsync(second)).GetRawText());
        Assert.Equal(7, firstDocument.RootElement.GetProperty("sequence").GetInt32());
        Assert.Equal(7, secondDocument.RootElement.GetProperty("sequence").GetInt32());
    }

    [Fact]
    public async Task SlowConsumerIsDisconnectedWithoutBlockingHealthyConsumers()
    {
        await using var source = new TestEventSource();
        await using var hub = new OneBotEventHub(source);
        var slow = hub.Subscribe(1);
        var healthy = hub.Subscribe(4);

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 1 }));
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 2 }));
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 3 }));

        // The healthy stream remains usable after its sibling overflowed.
        Assert.Equal(1, (await ReadAsync(healthy)).GetProperty("sequence").GetInt32());
        Assert.Equal(2, (await ReadAsync(healthy)).GetProperty("sequence").GetInt32());
        Assert.Equal(3, (await ReadAsync(healthy)).GetProperty("sequence").GetInt32());
        Assert.Equal(1, (await ReadAsync(slow)).GetProperty("sequence").GetInt32());
        var closed = await Assert.ThrowsAsync<ChannelClosedException>(async () => await ReadAsync(slow));
        Assert.IsType<SlowOneBotConsumerException>(closed.InnerException);
    }

    [Fact]
    public async Task InvalidSubscriberCapacityIsRejected()
    {
        await using var source = new TestEventSource();
        await using var hub = new OneBotEventHub(source);
        Assert.Throws<ArgumentOutOfRangeException>(() => hub.Subscribe(0));
    }

    [Fact]
    public async Task NonDisconnectingSubscriberDropsOldestAndRemainsUsable()
    {
        await using var source = new TestEventSource();
        await using var hub = new OneBotEventHub(source);
        var drops = 0;
        var subscriber = hub.Subscribe(1, disconnectOnOverflow: false, onDrop: () => Interlocked.Increment(ref drops));
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 1 }));
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 2 }));
        await TestAsync.WaitUntilAsync(() => Volatile.Read(ref drops) == 1, "drop-oldest observation");
        Assert.Equal(1, Volatile.Read(ref drops));
        Assert.Equal(2, (await ReadAsync(subscriber)).GetProperty("sequence").GetInt32());
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { sequence = 3 }));
        Assert.Equal(3, (await ReadAsync(subscriber)).GetProperty("sequence").GetInt32());
    }

    private static async Task<JsonElement> ReadAsync(ChannelReader<JsonElement> reader) =>
        await reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
}
