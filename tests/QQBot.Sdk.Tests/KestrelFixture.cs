using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace QQBot.Sdk.Tests;

internal sealed class KestrelFixture : IAsyncDisposable
{
    private readonly WebApplication _app;

    private KestrelFixture(WebApplication app) => _app = app;

    public Uri BaseAddress { get; private set; } = null!;

    public static Uri WebSocketUri(Uri httpBaseAddress, string path) =>
        new UriBuilder(httpBaseAddress) { Scheme = "ws", Path = path }.Uri;

    public static async Task<KestrelFixture> StartAsync(Action<WebApplication> configure)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
            server.Listen(IPAddress.Loopback, 0));
        WebApplication app = builder.Build();
        configure(app);
        await app.StartAsync();

        IServerAddressesFeature addresses = app.Services
            .GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!;
        return new KestrelFixture(app)
        {
            BaseAddress = new Uri(addresses.Addresses.Single())
        };
    }

    public static void MapWebSocket(
        WebApplication app,
        string path,
        Func<HttpContext, WebSocket, Task> handler)
    {
        app.UseWebSockets();
        app.Use(async (context, next) =>
        {
            if (!string.Equals(context.Request.Path.Value, path, StringComparison.Ordinal))
            {
                await next();
                return;
            }

            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            await handler(context, socket);
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal static class WebSocketTestHelpers
{
    public static async Task<JsonElement> ReceiveJsonAsync(WebSocket socket, CancellationToken cancellationToken = default)
    {
        using MemoryStream stream = new();
        byte[] buffer = new byte[4096];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("The peer closed before sending JSON.");
            }

            stream.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        stream.Position = 0;
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.Clone();
    }

    public static Task SendJsonAsync(WebSocket socket, object payload, CancellationToken cancellationToken = default)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        return socket.SendAsync(
            new ArraySegment<byte>(bytes),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);
    }

    public static object EventPayload => new
    {
        time = 1700000000,
        self_id = 10001,
        post_type = "meta_event",
        meta_event_type = "heartbeat",
        interval = 30000
    };

    public static async Task WaitForCloseAsync(WebSocket socket, CancellationToken cancellationToken = default)
    {
        byte[] buffer = new byte[4096];
        try
        {
            while (true)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer),
                    cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "test complete",
                        CancellationToken.None);
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The SDK intentionally aborts the socket when stopping.
        }
    }
}
