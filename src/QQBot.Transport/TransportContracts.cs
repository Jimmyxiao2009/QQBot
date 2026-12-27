using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Text.Json;
using QQBot.OneBot;

namespace QQBot.Transport;

public interface IOneBotApiHandler
{
    Task<OneBotResponse> HandleAsync(OneBotRequest request, CancellationToken cancellationToken);
}

public interface IOneBotEventSource
{
    ChannelReader<JsonElement> Events { get; }
}

public sealed class ChannelEventSource : IOneBotEventSource
{
    public ChannelEventSource(ChannelReader<JsonElement> reader) => Events = reader;
    public ChannelReader<JsonElement> Events { get; }
}

public interface IOneBotQuickOperationHandler
{
    Task<JsonElement?> HandleAsync(JsonElement eventPayload, JsonElement quickOperation, CancellationToken cancellationToken);
}

public sealed record TransportStateChanged(string EndpointId, string Kind, bool Connected, string? Error, DateTimeOffset Timestamp);

public interface ITransportStateSink
{
    void Publish(TransportStateChanged state);
}

public sealed class NullTransportStateSink : ITransportStateSink
{
    public static NullTransportStateSink Instance { get; } = new();
    public void Publish(TransportStateChanged state) { }
}

public sealed class OneBotEventHub : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, EventSubscription> _subscribers = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _pump;
    private int _disposed;

    public OneBotEventHub(IOneBotEventSource source, int capacity = 1024)
    {
        _pump = PumpAsync(source.Events);
    }

    private async Task PumpAsync(ChannelReader<JsonElement> reader)
    {
        try
        {
            await foreach (var item in reader.ReadAllAsync(_lifetime.Token).ConfigureAwait(false))
            {
                foreach (var subscription in _subscribers.Values)
                {
                    if (subscription.Channel.Writer.TryWrite(item)) continue;
                    if (subscription.DisconnectOnOverflow)
                    {
                        subscription.Channel.Writer.TryComplete(new SlowOneBotConsumerException("Event queue capacity exceeded; reconnect with a faster consumer."));
                        continue;
                    }
                    subscription.Channel.Reader.TryRead(out _);
                    subscription.Channel.Writer.TryWrite(item);
                    try { subscription.OnDrop?.Invoke(); } catch { /* Observability must not stop fan-out. */ }
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
        finally
        {
            foreach (var subscription in _subscribers.Values) subscription.Channel.Writer.TryComplete();
        }
    }

    public ChannelReader<JsonElement> Subscribe(int capacity = 256, bool disconnectOnOverflow = true, Action? onDrop = null)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        var channel = Channel.CreateBounded<JsonElement>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        _subscribers.TryAdd(Guid.NewGuid(), new EventSubscription(channel, disconnectOnOverflow, onDrop));
        return channel.Reader;
    }

    public void Unsubscribe(ChannelReader<JsonElement> reader)
    {
        foreach (var item in _subscribers)
            if (ReferenceEquals(item.Value.Channel.Reader, reader))
            {
                _subscribers.TryRemove(item.Key, out _);
                item.Value.Channel.Writer.TryComplete();
                break;
            }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        try { await _pump.ConfigureAwait(false); } catch (InvalidOperationException) { }
        _lifetime.Dispose();
    }
}

internal sealed record EventSubscription(Channel<JsonElement> Channel, bool DisconnectOnOverflow, Action? OnDrop);

public sealed class SlowOneBotConsumerException : InvalidOperationException
{
    public SlowOneBotConsumerException(string message) : base(message) { }
}

public static class OneBotWire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] Serialize(OneBotResponse response)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("status", response.Status);
            writer.WriteNumber("retcode", response.Retcode);
            writer.WritePropertyName("data");
            if (response.Data is { } data) writer.WriteRawValue(data.GetRawText());
            else writer.WriteNullValue();
            if (!string.IsNullOrEmpty(response.Wording)) writer.WriteString("wording", response.Wording);
            if (response.Echo is { } echo)
            {
                writer.WritePropertyName("echo");
                writer.WriteRawValue(echo.GetRawText());
            }
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static OneBotResponse Invalid(string wording, JsonElement? echo = null) => OneBotResponse.Fail(1400, wording, echo);
}
