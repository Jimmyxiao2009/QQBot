using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Net.Sockets;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using QQBot.Host.Configuration;
using QQBot.Host.Connections;
using QQBot.OneBot;
using QQBot.Transport;

namespace QQBot.Host.Tests.Connections;

public sealed class UnifiedOneBotConnectionTests
{
    [Fact]
    public async Task Start_supports_forward_reverse_api_events_and_post_together()
    {
        await using var source = new FakeEventSource();
        var configuration = Configuration();
        var api = new FakeApiHandler();
        var connection = UnifiedOneBotConnection.FromConfiguration(configuration, api, source, null);
        var states = new ConcurrentQueue<string>();
        connection.StateChanged += (_, _) => states.Enqueue(connection.State);

        await connection.StartAsync();

        Assert.Contains(connection.State, new[] { "running", "degraded" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var http = new HttpClient();
        using var httpResponse = await http.GetAsync(configuration.OneBot!.Forward!.Listen.TrimEnd('/') + "/get_status", timeout.Token);
        httpResponse.EnsureSuccessStatusCode();
        Assert.Equal(1, api.Calls);

        // The forward WebSocket must share the already-bound HTTP port, not open a second listener.
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(configuration.OneBot.Forward.Listen.Replace("http://", "ws://", StringComparison.Ordinal)), timeout.Token);
        await socket.SendAsync("{\"action\":\"get_status\",\"params\":{}}"u8.ToArray(), WebSocketMessageType.Text, true, timeout.Token);
        var buffer = new byte[4096];
        var result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
        Assert.Contains("\"status\":\"ok\"", System.Text.Encoding.UTF8.GetString(buffer, 0, result.Count));
        Assert.Equal(2, api.Calls);

        await connection.StopAsync();
        Assert.Equal("stopped", connection.State);
        Assert.Contains("starting", states);
        Assert.Contains("stopped", states);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Stop_does_not_dispose_account_source_or_shared_hub()
    {
        await using var source = new FakeEventSource();
        await using var hub = new OneBotAccountEventHub(source);
        var connection = UnifiedOneBotConnection.FromConfiguration(Configuration(), new FakeApiHandler(), source, null, accountEvents: hub);

        await connection.StartAsync();
        await connection.StopAsync();

        Assert.False(source.Disposed);
        var subscription = hub.Subscribe();
        subscription.Dispose();
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Each_endpoint_receives_its_own_event_subscription()
    {
        await using var source = new FakeEventSource();
        await using var hub = new OneBotAccountEventHub(source);
        var first = hub.Subscribe();
        var second = hub.Subscribe();
        var payload = JsonSerializer.SerializeToElement(new { self_id = 42L, post_type = "message" });

        Assert.True(source.Writer.TryWrite(payload));
        Assert.Equal(payload.GetRawText(), (await first.Events.ReadAsync()).GetRawText());
        Assert.Equal(payload.GetRawText(), (await second.Events.ReadAsync()).GetRawText());
    }

    [Fact]
    public async Task Access_token_file_rejects_group_or_other_permissions()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Path.GetTempPath(), "qqbot-token-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, "secret\n");
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
            await Assert.ThrowsAsync<InvalidOperationException>(() => AccessTokenFileReader.ReadAsync(path));

            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal("secret", await AccessTokenFileReader.ReadAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Invalid_forward_token_does_not_prevent_reverse_targets_from_starting()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var source = new FakeEventSource();
        var path = Path.Combine(Path.GetTempPath(), "qqbot-token-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, "secret\n");
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.OtherRead);
            var config = Configuration();
            config.OneBot!.Forward!.AccessTokenFile = path;
            var connection = UnifiedOneBotConnection.FromConfiguration(config, new FakeApiHandler(), source, null);

            await Assert.ThrowsAsync<AggregateException>(() => connection.StartAsync());
            Assert.Equal("degraded", connection.State);
            await connection.StopAsync();
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Disabled_targets_are_not_started_and_stop_is_idempotent()
    {
        await using var source = new FakeEventSource();
        var configuration = Configuration();
        configuration.OneBot!.Forward!.Enabled = false;
        foreach (var target in configuration.OneBot.ReverseWebSockets) target.Enabled = false;
        foreach (var target in configuration.OneBot.HttpPost) target.Enabled = false;
        var connection = UnifiedOneBotConnection.FromConfiguration(configuration, new FakeApiHandler(), source, null);

        await connection.StartAsync();
        Assert.Equal("failed", connection.State);
        var firstStop = connection.StopAsync();
        var secondStop = connection.StopAsync();
        Assert.Same(firstStop, secondStop);
        await Task.WhenAll(firstStop, secondStop);
        Assert.Equal("stopped", connection.State);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Post_queue_drop_publishes_connection_scoped_redacted_warning()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var source = new FakeEventSource();
        var sink = new RecordingStateSink();
        // A TCP server that never answers keeps the first POST in flight while later events queue.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var tokenPath = Path.Combine(Path.GetTempPath(), "qqbot-token-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(tokenPath, "secret-token-value\n");
        File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        try
        {
            var configuration = Configuration();
            configuration.OneBot!.Forward!.Enabled = false;
            configuration.OneBot.ReverseWebSockets.Clear();
            configuration.OneBot.HttpPost =
            [
                new()
                {
                    Id = "post",
                    Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/post",
                    AccessTokenFile = tokenPath,
                    Retry = new ReconnectConfiguration { InitialDelayMs = 100, MaxDelayMs = 100, MaxAttempts = 0, Jitter = 0 }
                }
            ];
            var connection = UnifiedOneBotConnection.FromConfiguration(configuration, new FakeApiHandler(), source, null, stateSink: sink);
            await connection.StartAsync();
            for (var i = 0; i < 300; i++)
                Assert.True(source.Writer.TryWrite(JsonSerializer.SerializeToElement(new { self_id = 1L, message = "sensitive-message-body", sequence = i })));

            var drop = await sink.Drop.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("connection:post", drop.EndpointId);
            Assert.Equal("http-post-drop", drop.Kind);
            Assert.False(drop.Connected);
            Assert.Contains("dropped events", drop.Error);
            Assert.DoesNotContain("secret-token-value", drop.Error);
            Assert.DoesNotContain("sensitive-message-body", drop.Error);
            Assert.Equal("degraded", connection.State);
            Assert.NotNull(connection.LastError);
            await connection.StopAsync();
        }
        finally
        {
            listener.Stop();
            File.Delete(tokenPath);
        }
    }

    private static ConnectionConfiguration Configuration()
    {
        var port = FreePort();
        return new ConnectionConfiguration
        {
            Id = "connection",
            AccountId = "123456",
            OneBot = new OneBotTransportConfiguration
            {
                Forward = new ForwardTransportConfiguration { Listen = $"http://127.0.0.1:{port}" },
                ReverseWebSockets =
                [
                    new() { Id = "api", Url = "ws://127.0.0.1:1/api", Mode = "api" },
                    new() { Id = "events", Url = "ws://127.0.0.1:1/events", Mode = "events" }
                ],
                HttpPost = [new() { Id = "post", Url = "http://127.0.0.1:1/post" }]
            }
        };
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class FakeApiHandler : IOneBotApiHandler
    {
        public int Calls { get; private set; }
        public Task<OneBotResponse> HandleAsync(OneBotRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(OneBotResponse.Ok());
        }
    }

    private sealed class FakeEventSource : IOneBotEventSource, IAsyncDisposable
    {
        private readonly Channel<JsonElement> _channel = Channel.CreateUnbounded<JsonElement>();
        public bool Disposed { get; private set; }
        public ChannelReader<JsonElement> Events => _channel.Reader;
        public ChannelWriter<JsonElement> Writer => _channel.Writer;
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            _channel.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingStateSink : ITransportStateSink
    {
        public TaskCompletionSource<TransportStateChanged> Drop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Publish(TransportStateChanged state)
        {
            if (state.Kind == "http-post-drop") Drop.TrySetResult(state);
        }
    }
}
