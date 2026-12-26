using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QQBot.OneBot;
using QQBot.Transport;
using Xunit;

namespace QQBot.Transport.Tests;

internal sealed class TestKestrelServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestKestrelServer(WebApplication app) => _app = app;

    public string BaseAddress { get; private set; } = "";

    public static async Task<TestKestrelServer> StartAsync(Action<WebApplication> map)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        map(app);
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        return new TestKestrelServer(app) { BaseAddress = addresses.Single() };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed class TestEventSource : IOneBotEventSource, IAsyncDisposable
{
    private readonly Channel<JsonElement> _channel = Channel.CreateBounded<JsonElement>(32);

    public ChannelReader<JsonElement> Events => _channel.Reader;

    public Task PublishAsync(JsonElement item) => _channel.Writer.WriteAsync(item).AsTask();

    public async ValueTask DisposeAsync() => _channel.Writer.TryComplete();
}

internal sealed class RecordingHandler : IOneBotApiHandler
{
    private readonly Func<OneBotRequest, CancellationToken, Task<OneBotResponse>> _handle;

    public RecordingHandler(Func<OneBotRequest, CancellationToken, Task<OneBotResponse>>? handle = null)
    {
        _handle = handle ?? ((request, _) => Task.FromResult(OneBotResponse.Ok(
            JsonSerializer.SerializeToElement(new { action = request.Action }),
            request.Echo)));
    }

    public Task<OneBotResponse> HandleAsync(OneBotRequest request, CancellationToken cancellationToken) =>
        _handle(request, cancellationToken);
}

internal sealed class RecordingStateSink : ITransportStateSink
{
    private readonly ConcurrentQueue<TransportStateChanged> _states = new();
    public IReadOnlyCollection<TransportStateChanged> States => _states.ToArray();
    public void Publish(TransportStateChanged state) => _states.Enqueue(state);
}

internal static class TestAsync
{
    public static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 5000)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        while (!condition())
        {
            try { await Task.Delay(20, timeout.Token); }
            catch (OperationCanceledException) { Assert.Fail($"Timed out waiting for {description}."); }
        }
    }

    public static Uri WebSocketUri(Uri endpoint)
    {
        var builder = new UriBuilder(endpoint) { Scheme = endpoint.Scheme == "https" ? "wss" : "ws" };
        return builder.Uri;
    }

    public static async Task<ClientWebSocket> ConnectAsync(Uri uri, string? token = null, string? queryToken = null)
    {
        if (queryToken is not null)
            uri = new UriBuilder(uri) { Query = "access_token=" + Uri.EscapeDataString(queryToken) }.Uri;
        var socket = new ClientWebSocket();
        if (token is not null) socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        await socket.ConnectAsync(uri, CancellationToken.None);
        return socket;
    }

    public static Task SendJsonAsync(WebSocket socket, object value, CancellationToken cancellationToken = default) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(value), WebSocketMessageType.Text, true, cancellationToken).AsTask();

    public static async Task<JsonDocument> ReceiveJsonAsync(WebSocket socket, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new InvalidOperationException($"WebSocket closed: {result.CloseStatus} {result.CloseStatusDescription}");
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        message.Position = 0;
        return await JsonDocument.ParseAsync(message, cancellationToken: cancellationToken);
    }

    public static string EventJson(int id) =>
        JsonSerializer.Serialize(new { post_type = "notice", notice_type = "test", self_id = 10001L, id });
}

internal static class SignatureTest
{
    public static string Sha1(string secret, byte[] body) =>
        "sha1=" + Convert.ToHexString(System.Security.Cryptography.HMACSHA1.HashData(
            Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();
}
