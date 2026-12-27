using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using QQBot.OneBot;
using QQBot.Transport;
using Xunit;

namespace QQBot.Transport.Tests;

public sealed class ReverseTransportTests
{
    [Fact]
    public async Task ApiClientSendsRoleHeadersAndReconnectsAfterDisconnect()
    {
        var handshakes = 0;
        var accepted = new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowServerReceive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? authorization = null;
        string? role = null;
        string? selfId = null;
        string? customHeader = null;
        await using var server = await TestKestrelServer.StartAsync(app =>
        {
            app.UseWebSockets();
            app.Run(async context =>
            {
                var attempt = Interlocked.Increment(ref handshakes);
                if (attempt == 1)
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return;
                }
                authorization = context.Request.Headers.Authorization.ToString();
                role = context.Request.Headers["X-Client-Role"].ToString();
                selfId = context.Request.Headers["X-Self-ID"].ToString();
                customHeader = context.Request.Headers["X-Test-Header"].ToString();
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                accepted.TrySetResult(socket);
                if (attempt > 2)
                {
                    reconnected.TrySetResult();
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted); }
                    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
                    return;
                }
                await CloseWhenReleasedAsync(context, socket, allowServerReceive.Task);
            });
        });
        await using var source = new TestEventSource();
        var states = new RecordingStateSink();
        await using var endpoint = new ReverseWebSocketEndpoint(new ReverseWebSocketConfiguration
        {
            Url = server.BaseAddress.Replace("http", "ws"),
            Mode = ReverseConnectionMode.Api,
            AccessToken = "test-only",
            Headers = new Dictionary<string, string> { ["X-Test-Header"] = "custom" },
            InitialDelay = TimeSpan.FromMilliseconds(100),
            MaxDelay = TimeSpan.FromMilliseconds(100),
            Jitter = 0
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(
            JsonSerializer.SerializeToElement(new { called = request.Action }), request.Echo))), source, states, 10001);

        await endpoint.StartAsync();
        var socket = await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Bearer test-only", authorization);
        Assert.Equal("API", role);
        Assert.Equal("10001", selfId);
        Assert.Equal("custom", customHeader);
        await TestAsync.SendJsonAsync(socket, new { action = "get_status", echo = 11 });
        using var response = await TestAsync.ReceiveJsonAsync(socket);
        Assert.Equal("get_status", response.RootElement.GetProperty("data").GetProperty("called").GetString());
        Assert.Equal(11, response.RootElement.GetProperty("echo").GetInt32());

        allowServerReceive.TrySetResult();
        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await TestAsync.WaitUntilAsync(() => states.States.Any(state => state.Connected), "reverse connected state");
    }

    [Fact]
    public async Task ApiAndEventTargetsRemainSeparateAndEventsUseTheCorrectRole()
    {
        var apiAccepted = new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventAccepted = new TaskCompletionSource<WebSocket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowServerReceive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? apiRole = null;
        string? eventRole = null;
        await using var server = await TestKestrelServer.StartAsync(app =>
        {
            app.UseWebSockets();
            app.Map("/api", branch => branch.Run(async context =>
            {
                apiRole = context.Request.Headers["X-Client-Role"].ToString();
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                apiAccepted.TrySetResult(socket);
                await CloseWhenReleasedAsync(context, socket, allowServerReceive.Task);
            }));
            app.Map("/event", branch => branch.Run(async context =>
            {
                eventRole = context.Request.Headers["X-Client-Role"].ToString();
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                eventAccepted.TrySetResult(socket);
                await CloseWhenReleasedAsync(context, socket, allowServerReceive.Task);
            }));
        });
        await using var source = new TestEventSource();
        await using var api = new ReverseWebSocketEndpoint(new ReverseWebSocketConfiguration
        {
            Url = server.BaseAddress.Replace("http", "ws") + "/api",
            Mode = ReverseConnectionMode.Api,
            InitialDelay = TimeSpan.FromMilliseconds(100),
            MaxDelay = TimeSpan.FromMilliseconds(100),
            Jitter = 0
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(null, request.Echo))), source);
        await using var events = new ReverseEventStream(new ReverseWebSocketConfiguration
        {
            Url = server.BaseAddress.Replace("http", "ws") + "/event",
            Mode = ReverseConnectionMode.Events,
            InitialDelay = TimeSpan.FromMilliseconds(100),
            MaxDelay = TimeSpan.FromMilliseconds(100),
            Jitter = 0
        }, source, selfId: 10001);
        await api.StartAsync();
        await events.StartAsync();

        var apiSocket = await apiAccepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var eventSocket = await eventAccepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("API", apiRole);
        Assert.Equal("Event", eventRole);
        await TestAsync.SendJsonAsync(apiSocket, new { action = "get_status", echo = "api" });
        using var apiResponse = await TestAsync.ReceiveJsonAsync(apiSocket);
        Assert.Equal("api", apiResponse.RootElement.GetProperty("echo").GetString());

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", sequence = 12 }));
        using var eventResponse = await TestAsync.ReceiveJsonAsync(eventSocket);
        Assert.Equal("notice", eventResponse.RootElement.GetProperty("post_type").GetString());
        Assert.Equal(12, eventResponse.RootElement.GetProperty("sequence").GetInt32());
        allowServerReceive.TrySetResult();
    }

    private static async Task CloseWhenReleasedAsync(HttpContext context, WebSocket socket, Task release)
    {
        try { await release.WaitAsync(context.RequestAborted); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return; }

        try
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "retry", context.RequestAborted);
        }
        catch (WebSocketException) { }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    }
}
