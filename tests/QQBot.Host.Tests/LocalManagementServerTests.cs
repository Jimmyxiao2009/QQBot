using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QQBot.Host.Configuration;
using QQBot.Host.Management;
using QQBot.Host.Metrics;

namespace QQBot.Host.Tests;

public sealed class LocalManagementServerTests
{
    [Fact]
    public async Task First_frame_must_authenticate_and_unauthorized_command_is_not_dispatched()
    {
        await using var fixture = await ManagementFixture.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, fixture.Port, fixture.Timeout.Token);
        using var stream = client.GetStream();

        await WriteFrameAsync(stream, new { id = "1", method = "status", @params = new { } }, fixture.Timeout.Token);
        var response = await ReadFrameOrEofAsync(stream, fixture.Timeout.Token);

        if (response is not null)
        {
            using var document = JsonDocument.Parse(response);
            Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("authentication_required", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal(0, fixture.Handler.Calls);
    }

    [Fact]
    public async Task Wrong_token_is_rejected_and_counted_as_an_auth_failure()
    {
        await using var fixture = await ManagementFixture.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, fixture.Port, fixture.Timeout.Token);
        using var stream = client.GetStream();

        await WriteFrameAsync(stream, AuthRequest("wrong-token"), fixture.Timeout.Token);
        var response = await ReadFrameOrEofAsync(stream, fixture.Timeout.Token);

        if (response is not null)
        {
            using var document = JsonDocument.Parse(response);
            Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("authentication_failed", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal(1, fixture.Metrics.Snapshot().ManagementAuthFailures);
        Assert.Equal(0, fixture.Handler.Calls);
    }

    [Fact]
    public async Task Valid_token_authenticates_and_allows_subsequent_commands()
    {
        await using var fixture = await ManagementFixture.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, fixture.Port, fixture.Timeout.Token);
        using var stream = client.GetStream();

        await WriteFrameAsync(stream, AuthRequest(fixture.Token), fixture.Timeout.Token);
        using var auth = JsonDocument.Parse((await ReadFrameOrEofAsync(stream, fixture.Timeout.Token))!);
        Assert.True(auth.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(auth.RootElement.GetProperty("result").GetProperty("authenticated").GetBoolean());

        await WriteFrameAsync(stream, new { id = "2", method = "status", @params = new { } }, fixture.Timeout.Token);
        using var status = JsonDocument.Parse((await ReadFrameOrEofAsync(stream, fixture.Timeout.Token))!);
        Assert.True(status.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("status", status.RootElement.GetProperty("result").GetProperty("method").GetString());
        Assert.Equal(1, fixture.Handler.Calls);
    }

    [Fact]
    public async Task Oversized_frame_is_rejected_without_dispatch()
    {
        await using var fixture = await ManagementFixture.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, fixture.Port, fixture.Timeout.Token);
        using var stream = client.GetStream();
        var oversized = new byte[fixture.Configuration.MaxFrameBytes + 1];
        Array.Fill(oversized, (byte)'x');

        await stream.WriteAsync(oversized, fixture.Timeout.Token);
        using var response = JsonDocument.Parse((await ReadFrameOrEofAsync(stream, fixture.Timeout.Token))!);

        Assert.False(response.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_frame", response.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, fixture.Handler.Calls);
    }

    [Fact]
    public async Task Handler_failure_is_isolated_to_one_command()
    {
        await using var fixture = await ManagementFixture.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, fixture.Port, fixture.Timeout.Token);
        using var stream = client.GetStream();
        await WriteFrameAsync(stream, AuthRequest(fixture.Token), fixture.Timeout.Token);
        _ = await ReadFrameOrEofAsync(stream, fixture.Timeout.Token);

        await WriteFrameAsync(stream, new { id = "2", method = "explode", @params = new { } }, fixture.Timeout.Token);
        using var failed = JsonDocument.Parse((await ReadFrameOrEofAsync(stream, fixture.Timeout.Token))!);
        Assert.False(failed.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("command_failed", failed.RootElement.GetProperty("error").GetProperty("code").GetString());

        await WriteFrameAsync(stream, new { id = "3", method = "status", @params = new { } }, fixture.Timeout.Token);
        using var succeeded = JsonDocument.Parse((await ReadFrameOrEofAsync(stream, fixture.Timeout.Token))!);
        Assert.True(succeeded.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { "explode", "status" }, fixture.Handler.Methods);
    }

    private static object AuthRequest(string token) => new { id = "auth", method = "auth", @params = new { token } };

    private static Task WriteFrameAsync(Stream stream, object request, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(request);
        var frame = new byte[json.Length + 1];
        json.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';
        return stream.WriteAsync(frame, cancellationToken).AsTask();
    }

    private static async Task<string?> ReadFrameOrEofAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0) return buffer.Length == 0 ? null : Encoding.UTF8.GetString(buffer.ToArray());
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.ToArray());
            buffer.WriteByte(one[0]);
            if (buffer.Length > 16 * 1024 * 1024) throw new InvalidDataException("Test response exceeded its safety limit.");
        }
    }

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class RecordingHandler : IManagementCommandHandler
    {
        public List<string> Methods { get; } = [];
        public int Calls => Methods.Count;
        public bool IsMutation(string method) => method.StartsWith("set.", StringComparison.Ordinal);

        public Task<JsonElement> HandleAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
        {
            Methods.Add(method);
            if (method == "explode") throw new InvalidOperationException("synthetic handler failure");
            return Task.FromResult(JsonSerializer.SerializeToElement(new { method }));
        }
    }

    private sealed class ManagementFixture : IAsyncDisposable
    {
        private readonly TestTemporaryDirectory _temporary;
        private readonly LocalManagementServer _server;

        private ManagementFixture(
            LocalManagementServer server,
            ManagementConfiguration configuration,
            TestTemporaryDirectory temporary,
            RecordingHandler handler,
            HostMetrics metrics,
            int port)
        {
            _server = server;
            _temporary = temporary;
            Handler = handler;
            Metrics = metrics;
            Port = port;
            Token = File.ReadAllText(configuration.TokenFile).Trim();
            Configuration = configuration;
        }

        public ManagementConfiguration Configuration { get; }
        public string Token { get; }
        public int Port { get; }
        public RecordingHandler Handler { get; }
        public HostMetrics Metrics { get; }
        public CancellationTokenSource Timeout { get; } = new(TimeSpan.FromSeconds(10));

        public static async Task<ManagementFixture> StartAsync()
        {
            var port = FreeLoopbackPort();
            var temporary = new TestTemporaryDirectory();
            var configuration = new ManagementConfiguration
            {
                Listen = $"tcp:127.0.0.1:{port}",
                TokenFile = System.IO.Path.Combine(temporary.Path, "management.token"),
                MaxFrameBytes = 1024,
                IdleTimeoutSeconds = 5,
                MaxClients = 8
            };
            var handler = new RecordingHandler();
            var tokens = new ManagementTokenProvider(configuration.TokenFile);
            var metrics = new HostMetrics();
            var server = new LocalManagementServer(configuration, handler, tokens, metrics);
            var fixture = new ManagementFixture(server, configuration, temporary, handler, metrics, port);
            await server.StartAsync();
            return fixture;
        }

        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync();
            Timeout.Dispose();
            _temporary.Dispose();
        }
    }
}
