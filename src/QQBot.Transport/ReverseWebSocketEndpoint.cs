using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QQBot.OneBot;

namespace QQBot.Transport;

public sealed class ReverseWebSocketEndpoint : IAsyncDisposable
{
    private readonly ReverseWebSocketConfiguration _configuration;
    private readonly IOneBotApiHandler _handler;
    private readonly IOneBotEventSource _events;
    private readonly ITransportStateSink _stateSink;
    private readonly long? _selfId;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<string, ClientWebSocket> _sockets = new(StringComparer.Ordinal);
    private Task? _run;

    public ReverseWebSocketEndpoint(ReverseWebSocketConfiguration configuration, IOneBotApiHandler handler,
        IOneBotEventSource events, ITransportStateSink? stateSink = null, long? selfId = null)
    {
        configuration.Validate();
        _configuration = configuration;
        _handler = handler;
        _events = events;
        _stateSink = stateSink ?? NullTransportStateSink.Instance;
        _selfId = selfId;
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_configuration.Mode == ReverseConnectionMode.Events) return Task.CompletedTask;
        _run = RunAsync(_lifetime.Token);
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var delay = _configuration.InitialDelay;
        var attempts = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            string? error = null;
            try
            {
                using var socket = new ClientWebSocket();
                foreach (var header in _configuration.Headers) socket.Options.SetRequestHeader(header.Key, header.Value);
                if (!string.IsNullOrWhiteSpace(_configuration.AccessToken)) socket.Options.SetRequestHeader("Authorization", "Bearer " + _configuration.AccessToken);
                socket.Options.SetRequestHeader("X-Client-Role", _configuration.Mode == ReverseConnectionMode.Api ? "API" : "Universal");
                if (_selfId is { } selfId) socket.Options.SetRequestHeader("X-Self-ID", selfId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await socket.ConnectAsync(new Uri(_configuration.Url), cancellationToken).ConfigureAwait(false);
                attempts = 0;
                _sockets[_configuration.Id] = socket;
                _stateSink.Publish(new TransportStateChanged(_configuration.Id, "reverse-ws", true, null, DateTimeOffset.UtcNow));
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var active = new List<Task>();
                if (_configuration.Mode != ReverseConnectionMode.Events) active.Add(ReceiveApiAsync(socket, connection.Token));
                if (_configuration.Mode != ReverseConnectionMode.Api) active.Add(SendEventsAsync(socket, connection.Token));
                await Task.WhenAny(active).ConfigureAwait(false);
                await connection.CancelAsync().ConfigureAwait(false);
                try { await Task.WhenAll(active).ConfigureAwait(false); }
                catch (OperationCanceledException) when (connection.IsCancellationRequested) { }
                delay = _configuration.InitialDelay;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or InvalidOperationException or InvalidDataException or JsonException or SocketException)
            {
                error = ex.Message;
            }
            finally { _sockets.TryRemove(_configuration.Id, out _); }
            attempts++;
            if (_configuration.MaxAttempts > 0 && attempts >= _configuration.MaxAttempts) break;
            _stateSink.Publish(new TransportStateChanged(_configuration.Id, "reverse-ws", false, error, DateTimeOffset.UtcNow));
            try { await Task.Delay(WithJitter(delay), cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            delay = TimeSpan.FromMilliseconds(Math.Min(_configuration.MaxDelay.TotalMilliseconds, delay.TotalMilliseconds * _configuration.Multiplier));
        }
    }

    private TimeSpan WithJitter(TimeSpan delay)
    {
        var delta = delay.TotalMilliseconds * _configuration.Jitter;
        return TimeSpan.FromMilliseconds(Math.Max(0, delay.TotalMilliseconds + Random.Shared.NextDouble() * delta * 2 - delta));
    }

    private async Task ReceiveApiAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closing", cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (message.Length + result.Count > _configuration.MaxMessageBytes) throw new InvalidDataException("Reverse API frame exceeds limit.");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            message.Position = 0;
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (!root.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.String) continue;
            var echo = root.TryGetProperty("echo", out var e) ? e.Clone() : (JsonElement?)null;
            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var response = await _handler.HandleAsync(new OneBotRequest { Action = action.GetString()!, Params = parameters, Echo = echo, CancellationToken = timeout.Token }, timeout.Token).ConfigureAwait(false);
            var bytes = OneBotWire.Serialize(response);
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false); }
            finally { _sendLock.Release(); }
        }
    }

    private async Task SendEventsAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        await foreach (var item in _events.Events.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(item, OneBotWire.Json);
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false); }
            finally { _sendLock.Release(); }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        foreach (var socket in _sockets.Values)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Shutdown", cancellationToken).ConfigureAwait(false); }
            catch (WebSocketException) { }
        }
        if (_run is not null) await _run.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _sendLock.Dispose();
    }
}
