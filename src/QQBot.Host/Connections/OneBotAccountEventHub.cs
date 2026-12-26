using System.Threading.Channels;
using System.Text.Json;
using QQBot.Transport;

namespace QQBot.Host.Connections;

/// <summary>
/// Account-lifetime fan-out for OneBot JSON events. Multiple connections may share this hub;
/// every endpoint gets its own bounded subscription instead of competing for the source reader.
/// </summary>
public sealed class OneBotAccountEventHub : IAsyncDisposable
{
    private readonly OneBotEventHub _hub;
    private int _disposed;

    public OneBotAccountEventHub(IOneBotEventSource source, int capacity = 1024)
    {
        ArgumentNullException.ThrowIfNull(source);
        _hub = new OneBotEventHub(source, capacity);
    }

    public OneBotEventSubscription Subscribe(int capacity = 256, bool disconnectOnOverflow = true, Action? onDrop = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new OneBotEventSubscription(_hub, _hub.Subscribe(capacity, disconnectOnOverflow, onDrop));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _hub.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>A single endpoint subscription. Disposing it never disposes the account source or hub.</summary>
public sealed class OneBotEventSubscription : IOneBotEventSource, IDisposable
{
    private readonly OneBotEventHub _hub;
    private int _disposed;

    internal OneBotEventSubscription(OneBotEventHub hub, ChannelReader<JsonElement> reader)
    {
        _hub = hub;
        Events = reader;
    }

    public ChannelReader<JsonElement> Events { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _hub.Unsubscribe(Events);
    }
}
