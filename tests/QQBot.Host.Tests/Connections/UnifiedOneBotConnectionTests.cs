using System.Net;
using System.Net.Sockets;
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
        var connection = UnifiedOneBotConnection.FromConfiguration(Configuration(), new FakeApiHandler(), source, null);

        await connection.StartAsync();

        Assert.Contains(connection.State, new[] { "running", "degraded" });
        await connection.StopAsync();
        Assert.Equal("stopped", connection.State);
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
        public Task<OneBotResponse> HandleAsync(OneBotRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(OneBotResponse.Ok());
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
}
