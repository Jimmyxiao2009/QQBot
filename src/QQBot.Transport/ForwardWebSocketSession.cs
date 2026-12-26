using System.Net.WebSockets;
using System.Text.Json;
using QQBot.OneBot;

namespace QQBot.Transport;

internal sealed class ForwardWebSocketSession
{
    private readonly WebSocket _socket;
    private readonly WebSocketListenerConfiguration _configuration;
    private readonly IOneBotApiHandler _handler;
    private readonly IOneBotEventSource _events;
    private readonly bool _allowEvents;
    private readonly bool _allowApi;
    private readonly SemaphoreSlim _apiSlots = new(64, 64);
    private readonly HashSet<Task> _apiTasks = [];
    private readonly Channel<JsonElement> _queue = Channel.CreateBounded<JsonElement>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private long _lastActivityTicks = DateTimeOffset.UtcNow.UtcTicks;

    public ForwardWebSocketSession(WebSocket socket, WebSocketListenerConfiguration configuration,
        IOneBotApiHandler handler, IOneBotEventSource events, bool allowEvents = true, bool allowApi = true)
    {
        _socket = socket;
        _configuration = configuration;
        _handler = handler;
        _events = events;
        _allowEvents = allowEvents;
        _allowApi = allowApi;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var receive = _allowApi ? ReceiveApiAsync(linked.Token) : NeverAsync(linked.Token);
        var pump = _allowEvents ? PumpEventsAsync(linked.Token) : NeverAsync(linked.Token);
        var send = SendQueueAsync(linked.Token);
        var idle = IdleGuardAsync(linked.Token);
        await Task.WhenAny(receive, pump, send, idle).ConfigureAwait(false);
        await linked.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(receive, pump, send, idle).ConfigureAwait(false); }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (WebSocketException) { }
        catch (IOException) { }
        _queue.Writer.TryComplete();
        Task[] pending;
        lock (_apiTasks) pending = _apiTasks.ToArray();
        try { await Task.WhenAll(pending).ConfigureAwait(false); }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (WebSocketException) { }
        _apiSlots.Dispose();
        if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None).ConfigureAwait(false); }
            catch (WebSocketException) { }
        }
    }

    private async Task ReceiveApiAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (_socket.State == WebSocketState.Open)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                Interlocked.Exchange(ref _lastActivityTicks, DateTimeOffset.UtcNow.UtcTicks);
                if (result.MessageType == WebSocketMessageType.Close) return;
                if (message.Length + result.Count > _configuration.MaxRequestBytes)
                    throw new InvalidDataException("WebSocket API frame exceeds the configured limit.");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            message.Position = 0;
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.String)
            {
                var malformedEcho = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("echo", out var malformedValue)
                    ? malformedValue.Clone() : (JsonElement?)null;
                await _queue.Writer.WriteAsync(OneBotWire.Serialize(OneBotWire.Invalid("action must be a string", malformedEcho)), cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (!_allowApi) continue;
            var echo = root.TryGetProperty("echo", out var e) ? e.Clone() : (JsonElement?)null;
            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
            var actionName = action.GetString()!;
            Task task;
            lock (_apiTasks)
            {
                if (_apiTasks.Count >= 256) throw new InvalidDataException("Too many pending WebSocket API requests.");
                task = HandleApiAsync(actionName, parameters, echo, cancellationToken);
                _apiTasks.Add(task);
            }
            _ = task.ContinueWith(completed =>
            {
                lock (_apiTasks) _apiTasks.Remove(completed);
                _ = completed.Exception;
            }, TaskScheduler.Default);
        }
    }

    private async Task HandleApiAsync(string action, JsonElement parameters, JsonElement? echo, CancellationToken cancellationToken)
    {
        await _apiSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var response = await _handler.HandleAsync(new OneBotRequest { Action = action, Params = parameters, Echo = echo, CancellationToken = cancellationToken }, cancellationToken).ConfigureAwait(false);
            await _queue.Writer.WriteAsync(OneBotWire.Serialize(response), cancellationToken).ConfigureAwait(false);
        }
        finally { _apiSlots.Release(); }
    }

    private static async Task NeverAsync(CancellationToken cancellationToken) => await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);

    private async Task PumpEventsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in _events.Events.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(item, OneBotWire.Json);
                if (bytes.Length > _configuration.MaxEventQueueBytes)
                {
                    await _socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Event too large", cancellationToken).ConfigureAwait(false);
                    return;
                }
                await _queue.Writer.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
    }

    private async Task SendQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (var payload in _queue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await _socket.SendAsync(payload, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastActivityTicks, DateTimeOffset.UtcNow.UtcTicks);
        }
    }

    private async Task IdleGuardAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(_configuration.IdleTimeout, cancellationToken).ConfigureAwait(false);
            if (_socket.State != WebSocketState.Open || DateTimeOffset.UtcNow.UtcTicks - Interlocked.Read(ref _lastActivityTicks) < _configuration.IdleTimeout.Ticks) continue;
            await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Idle timeout", cancellationToken).ConfigureAwait(false);
            return;
        }
    }
}
