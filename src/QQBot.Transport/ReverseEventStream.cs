using System.Net.WebSockets;
using System.Net.Sockets;
using System.Text.Json;
using QQBot.OneBot;

namespace QQBot.Transport;

public sealed class ReverseEventStream : IAsyncDisposable
{
    private readonly ReverseWebSocketConfiguration _configuration;
    private readonly IOneBotEventSource _events;
    private readonly ITransportStateSink _stateSink;
    private readonly long? _selfId;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _run;

    public ReverseEventStream(ReverseWebSocketConfiguration configuration, IOneBotEventSource events, ITransportStateSink? stateSink = null, long? selfId = null)
    {
        configuration.Validate();
        _configuration = configuration;
        _events = events;
        _stateSink = stateSink ?? NullTransportStateSink.Instance;
        _selfId = selfId;
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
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
                socket.Options.SetRequestHeader("X-Client-Role", "Event");
                if (_selfId is { } selfId) socket.Options.SetRequestHeader("X-Self-ID", selfId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await socket.ConnectAsync(new Uri(_configuration.Url), cancellationToken).ConfigureAwait(false);
                attempts = 0;
                _stateSink.Publish(new TransportStateChanged(_configuration.Id, "reverse-ws-events", true, null, DateTimeOffset.UtcNow));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var send = SendEventsAsync(socket, linked.Token);
                var monitor = MonitorCloseAsync(socket, linked.Token);
                await Task.WhenAny(send, monitor).ConfigureAwait(false);
                await linked.CancelAsync().ConfigureAwait(false);
                try { await Task.WhenAll(send, monitor).ConfigureAwait(false); }
                catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
                delay = _configuration.InitialDelay;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or InvalidOperationException or SocketException or InvalidDataException) { error = ex.Message; }
            attempts++;
            if (_configuration.MaxAttempts > 0 && attempts >= _configuration.MaxAttempts) break;
            _stateSink.Publish(new TransportStateChanged(_configuration.Id, "reverse-ws-events", false, error, DateTimeOffset.UtcNow));
            var jitter = delay.TotalMilliseconds * _configuration.Jitter;
            var actual = TimeSpan.FromMilliseconds(Math.Max(0, delay.TotalMilliseconds + Random.Shared.NextDouble() * jitter * 2 - jitter));
            try { await Task.Delay(actual, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            delay = TimeSpan.FromMilliseconds(Math.Min(_configuration.MaxDelay.TotalMilliseconds, delay.TotalMilliseconds * _configuration.Multiplier));
        }
    }

    private async Task SendEventsAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        await foreach (var item in _events.Events.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(item, OneBotWire.Json), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    }

    private async Task MonitorCloseAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return;
            if (result.EndOfMessage is false) throw new InvalidDataException("Unexpected fragmented message on event-only reverse WebSocket.");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_run is not null) await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
