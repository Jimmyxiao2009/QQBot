using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QQBot.Cli;
using Xunit;

namespace QQBot.Cli.Tests;

public sealed class ManagementClientTests
{
    [Fact]
    public async Task AuthenticatesBeforeRequestAndCorrelatesResponse()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = ServeAsync(listener, async stream =>
        {
            var first = await ReadFrameAsync(stream);
            using var firstJson = JsonDocument.Parse(first);
            Assert.Equal("auth", firstJson.RootElement.GetProperty("method").GetString());
            Assert.False(firstJson.RootElement.TryGetProperty("token", out _));
            Assert.Equal("secret-token-value", firstJson.RootElement.GetProperty("params").GetProperty("token").GetString());
            await WriteAsync(stream, new { id = "1", ok = true, result = new { authenticated = true } });

            var second = await ReadFrameAsync(stream);
            using var secondJson = JsonDocument.Parse(second);
            Assert.Equal("host.snapshot", secondJson.RootElement.GetProperty("method").GetString());
            await WriteAsync(stream, new { method = "account.state", @params = new { accountId = "a", state = "Online" } });
            await WriteAsync(stream, new { id = secondJson.RootElement.GetProperty("id").GetString(), ok = true, result = new { version = "test" } });
        });
        using var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var client = new ManagementClient(clientSocket.GetStream(), 1024 * 1024, TimeSpan.FromSeconds(5));
        JsonElement? notification = null;
        client.Notification += value => notification = value;
        await client.AuthenticateAsync("secret-token-value");
        var result = await client.RequestAsync("host.snapshot", new { });
        Assert.Equal("test", result.GetProperty("version").GetString());
        await server.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(notification);
        Assert.Equal("account.state", notification.Value.GetProperty("method").GetString());
    }

    [Fact]
    public async Task AuthenticationFailureHasStableExitCode()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = ServeAsync(listener, async stream =>
        {
            _ = await ReadFrameAsync(stream);
            await WriteAsync(stream, new { id = "1", ok = false, error = new { code = "authentication_failed", message = "Authentication failed." } });
        });
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var client = new ManagementClient(socket.GetStream(), 1024 * 1024, TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<AuthenticationException>(() => client.AuthenticateAsync("wrong"));
        Assert.Equal(ExitCodes.Authentication, error.ExitCode);
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RejectsOversizedIncomingFrame()
    {
        using var stream = new MemoryStream();
        stream.Write(Encoding.UTF8.GetBytes(new string('x', 2048) + "\n"));
        stream.Position = 0;
        await using var client = new ManagementClient(stream, 1024, TimeSpan.FromSeconds(5));
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += _ => disconnected.TrySetResult();
        var error = await Assert.ThrowsAsync<ManagementException>(async () => await client.AuthenticateAsync("token"));
        Assert.Contains("size limit", error.Message);
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task HandlesCoalescedFramesAndUnknownResponseIds()
    {
        var bytes = Encoding.UTF8.GetBytes(
            "{\"method\":\"log\",\"params\":{\"Level\":\"info\",\"Message\":\"hello\"}}\n" +
            "{\"id\":\"unknown\",\"ok\":true,\"result\":{}}\n");
        await using var client = new ManagementClient(new MemoryStream(bytes), 1024 * 1024, TimeSpan.FromSeconds(5));
        var notification = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Notification += value => notification.TrySetResult(value);
        var value = await notification.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("log", value.GetProperty("method").GetString());
    }

    [Fact]
    public void ManagementAddressRejectsNonLoopback()
    {
        Assert.Throws<ConfigurationCliException>(() => ManagementEndpoint.Parse("tcp:0.0.0.0:3000"));
        Assert.Throws<ConfigurationCliException>(() => ManagementEndpoint.Parse("unix:relative.sock"));
        Assert.Equal(IPAddress.IPv6Loopback, ManagementEndpoint.Parse("tcp:[::1]:3000").TcpAddress);
    }

    private static async Task ServeAsync(TcpListener listener, Func<NetworkStream, Task> handler)
    {
        using var socket = await listener.AcceptSocketAsync();
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        await handler(stream);
        listener.Stop();
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (await stream.ReadAsync(one) is 1)
        {
            if (one[0] == '\n') return buffer.ToArray();
            buffer.WriteByte(one[0]);
            Assert.True(buffer.Length < 1024 * 1024);
        }
        throw new EndOfStreamException();
    }

    private static async Task WriteAsync(Stream stream, object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await stream.WriteAsync(bytes.Concat(new byte[] { (byte)'\n' }).ToArray());
    }
}
