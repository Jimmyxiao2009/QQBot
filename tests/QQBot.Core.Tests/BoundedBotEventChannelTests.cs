using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;

namespace QQBot.Core.Tests;

public class BoundedBotEventChannelTests
{
    private static long _messageSequence;

    [Fact]
    public async Task DeduplicatesByAccountAndStableEventKey()
    {
        var queue = new BoundedBotEventChannel(4);
        var message = Message("qq-1", "same");
        Assert.True(queue.TryWrite(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow)));
        Assert.False(queue.TryWrite(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow)));
        Assert.True(queue.TryWrite(MessageBotEvent.FromMessage(Message("qq-2", "same"), DateTimeOffset.UtcNow)));
        Assert.Equal(2, await ReadAll(queue));
    }

    [Fact]
    public async Task WaitModeWaitsWithoutDroppingAndReleasesAfterRead()
    {
        var queue = new BoundedBotEventChannel(1);
        var first = Event("first");
        var second = Event("second");
        Assert.True(queue.TryWrite(first));
        Assert.False(queue.TryWrite(second));
        var pending = queue.WriteAsync(second);
        Assert.False(pending.IsCompleted);
        Assert.Equal(first, await queue.Reader.ReadAsync());
        Assert.True(await pending);
        Assert.Equal(second, await queue.Reader.ReadAsync());
    }

    [Fact]
    public async Task DuplicateWhileFullDoesNotConsumeCapacity()
    {
        var queue = new BoundedBotEventChannel(2);
        var first = Event("same");
        var blocker = Event("blocker");
        Assert.True(queue.TryWrite(first));
        Assert.True(queue.TryWrite(blocker));
        Assert.False(await queue.WriteAsync(Event("same")));
        Assert.False(queue.TryWrite(Event("other")));
        Assert.Equal(first, await queue.Reader.ReadAsync());
        Assert.True(queue.TryWrite(Event("other")));
        Assert.False(queue.TryWrite(Event("third")));
        Assert.Equal(blocker, await queue.Reader.ReadAsync());
        Assert.Equal("other", (await queue.Reader.ReadAsync()).EventKey);
    }

    [Fact]
    public async Task DropOldestEvictsOldestEventNotNewest()
    {
        var queue = new BoundedBotEventChannel(2, EventBackpressureMode.DropOldest);
        var first = Event("first");
        var second = Event("second");
        var third = Event("third");
        Assert.True(queue.TryWrite(first));
        Assert.True(queue.TryWrite(second));
        Assert.True(queue.TryWrite(third));
        Assert.Equal(second, await queue.Reader.ReadAsync());
        Assert.Equal(third, await queue.Reader.ReadAsync());
    }

    [Fact]
    public void DroppedEventIdentityCanBeRetried()
    {
        var queue = new BoundedBotEventChannel(1, EventBackpressureMode.DropOldest);
        var first = Event("same");
        Assert.True(queue.TryWrite(first));
        Assert.True(queue.TryWrite(Event("other")));
        Assert.True(queue.TryWrite(first));
        Assert.True(queue.Reader.TryRead(out var retried));
        Assert.Equal(first, retried!);
    }

    [Fact]
    public async Task CancellationDoesNotEnqueue()
    {
        var queue = new BoundedBotEventChannel(1);
        Assert.True(queue.TryWrite(Event("first")));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queue.WriteAsync(Event("second"), cancellation.Token).AsTask());
        Assert.Equal("first", (await queue.Reader.ReadAsync()).EventKey);
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public async Task CompletionClosesReader()
    {
        var queue = new BoundedBotEventChannel(1);
        queue.TryComplete();
        await queue.Reader.Completion;
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public async Task ConcurrentDuplicateWritersOnlyEnqueueOnce()
    {
        var queue = new BoundedBotEventChannel(4);
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => queue.WriteAsync(Event("same")).AsTask()));
        Assert.Single(results, result => result);
        Assert.Equal(1, await ReadAll(queue));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CapacityMustBePositive(int capacity) => Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedBotEventChannel(capacity));

    private static MessageBotEvent Event(string key) => MessageBotEvent.FromMessage(Message("qq-1", key), DateTimeOffset.UtcNow, key);

    private static ChatMessage Message(string account, string key)
    {
        var id = AccountId.Create(account);
        var protocolKey = new ProtocolMessageKey(id, PeerKind.Private, "123", Interlocked.Increment(ref _messageSequence), 1, 1_700_000_000);
        return new ChatMessage(id, ChatId.Private("123"), "123", DateTimeOffset.UtcNow)
        {
            ProtocolKey = protocolKey,
            Segments = [MessageSegment.Text("hello")]
        };
    }

    private static async Task<int> ReadAll(BoundedBotEventChannel queue)
    {
        var count = 0;
        while (queue.Reader.TryRead(out _))
            count++;
        return await Task.FromResult(count);
    }
}
