using System.Net.WebSockets;
using System.Text.Json;
using QQBot.Sdk.Models;
using Xunit;

namespace QQBot.Sdk.Tests;

public sealed class OneBotWebSocketClientTests
{
    [Fact]
    public async Task Forward_CallsApiWithEcho_ReceivesEvent_AndSendsBearerToken()
    {
        TaskCompletionSource<string> authorization = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<JsonElement> requestReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<OneBotEvent> eventReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (context, socket) =>
            {
                authorization.SetResult(context.Request.Headers.Authorization.ToString());
                JsonElement request = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                requestReceived.SetResult(request);
                await WebSocketTestHelpers.SendJsonAsync(socket, WebSocketTestHelpers.EventPayload);
                await WebSocketTestHelpers.SendJsonAsync(socket, new
                {
                    status = "ok",
                    retcode = 0,
                    data = new { message_id = 42 },
                    echo = request.GetProperty("echo")
                });
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(
            KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"),
            "secret-token");
        client.EventReceived += (_, args) => eventReceived.TrySetResult(args.Event);
        await client.StartAsync();

        OneBotApiResponse response = await client.CallAsync(
            "send_private_msg",
            new { user_id = 10001, message = "你好" },
            JsonSerializer.SerializeToElement("ws-echo-1"));

        JsonElement request = await requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        OneBotEvent receivedEvent = await eventReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Bearer secret-token", await authorization.Task);
        Assert.Equal("send_private_msg", request.GetProperty("action").GetString());
        Assert.Equal(10001, request.GetProperty("params").GetProperty("user_id").GetInt32());
        Assert.Equal("你好", request.GetProperty("params").GetProperty("message").GetString());
        Assert.Equal("ws-echo-1", request.GetProperty("echo").GetString());
        Assert.True(response.IsSucceeded);
        Assert.Equal("ws-echo-1", response.Echo?.GetString());
        Assert.Equal(42, response.GetData<WebSocketMessageResult>()?.MessageId);
        Assert.Equal("meta_event", receivedEvent.PostType);
        Assert.Equal(10001, receivedEvent.SelfId);
        Assert.Equal("heartbeat", receivedEvent.Raw.GetProperty("meta_event_type").GetString());
    }

    [Fact]
    public async Task ConcurrentCalls_AreCorrelatedOutOfOrder_AndStructuredEchoIsPreserved()
    {
        TaskCompletionSource bothRequestsReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                JsonElement first = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                JsonElement second = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                bothRequestsReceived.SetResult();
                SemaphoreSlim sendGate = new(1, 1);

                async Task ReplyAsync(JsonElement request, int delay)
                {
                    await Task.Delay(delay);
                    await sendGate.WaitAsync();
                    try
                    {
                        await WebSocketTestHelpers.SendJsonAsync(socket, new
                        {
                            status = "ok",
                            retcode = 0,
                            data = new { value = request.GetProperty("params").GetProperty("user_id").GetInt32() },
                            echo = request.GetProperty("echo")
                        });
                    }
                    finally
                    {
                        sendGate.Release();
                    }
                }

                await Task.WhenAll(ReplyAsync(first, 150), ReplyAsync(second, 0));
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"));
        await client.StartAsync();
        using JsonDocument structuredEcho = JsonDocument.Parse("""{ "nested": [1, 2], "text": "原样" }""");

        Task<OneBotApiResponse> firstCall = client.CallAsync(
            "get_user_info",
            new { user_id = 1 },
            structuredEcho.RootElement);
        Task<OneBotApiResponse> secondCall = client.CallAsync(
            "get_user_info",
            new { user_id = 2 },
            JsonSerializer.SerializeToElement(2));
        OneBotApiResponse[] responses = await Task.WhenAll(firstCall, secondCall)
            .WaitAsync(TimeSpan.FromSeconds(5));

        await bothRequestsReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, responses[0].GetData<WebSocketValueResult>()?.Value);
        Assert.Equal(2, responses[1].GetData<WebSocketValueResult>()?.Value);
        Assert.Equal(2, responses[1].Echo?.GetInt32());
        Assert.Equal("原样", responses[0].Echo?.GetProperty("text").GetString());
    }

    [Fact]
    public async Task FailedAction_ThrowsExceptionWithPeerRetcodeAndWording()
    {
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                JsonElement request = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                await WebSocketTestHelpers.SendJsonAsync(socket, new
                {
                    status = "failed",
                    retcode = 200,
                    data = (object?)null,
                    wording = "user not found",
                    echo = request.GetProperty("echo")
                });
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"));
        await client.StartAsync();
        OneBotApiException exception = await Assert.ThrowsAsync<OneBotApiException>(() =>
            client.CallAsync("get_user_info", new { user_id = -1 }));

        Assert.Equal(200, exception.RetCode);
        Assert.Equal("user not found", exception.Wording);
        Assert.Null(exception.HttpStatusCode);
    }

    [Fact]
    public async Task EchoCorrelation_IgnoresObjectPropertyOrderAndNumberSpelling()
    {
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                const string response = """
                    {"status":"ok","retcode":0,"data":{"online":true},"echo":{"b":2,"a":1,"n":1,"big":1e30}}
                    """;
                await socket.SendAsync(
                    new ArraySegment<byte>(System.Text.Encoding.UTF8.GetBytes(response)),
                    WebSocketMessageType.Text,
                    endOfMessage: true,
                    CancellationToken.None);
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"));
        await client.StartAsync();
        using JsonDocument echo = JsonDocument.Parse("""{"a":1.0,"n":1e0,"big":1000000000000000000000000000000,"b":2}""");

        OneBotApiResponse response = await client.CallAsync("get_status", echo: echo.RootElement)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(response.IsSucceeded);
        Assert.Equal(2, response.Echo?.GetProperty("b").GetInt32());
    }

    [Fact]
    public async Task Reverse_SendsRequiredHeaders_AndSupportsApiAndEventOnUniversalConnection()
    {
        TaskCompletionSource<string> authorization = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string> selfId = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string> role = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<OneBotEvent> eventReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (context, socket) =>
            {
                authorization.SetResult(context.Request.Headers.Authorization.ToString());
                selfId.SetResult(context.Request.Headers["X-Self-ID"].ToString());
                role.SetResult(context.Request.Headers["X-Client-Role"].ToString());
                await WebSocketTestHelpers.SendJsonAsync(socket, WebSocketTestHelpers.EventPayload);
                JsonElement request = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                await WebSocketTestHelpers.SendJsonAsync(socket, new
                {
                    status = "ok",
                    retcode = 0,
                    data = new { online = true },
                    echo = request.GetProperty("echo")
                });
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(new OneBotWebSocketOptions
        {
            Uri = KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"),
            Mode = OneBotWebSocketMode.Reverse,
            Role = OneBotWebSocketRole.Universal,
            AccessToken = "reverse-token",
            SelfId = 10001
        });
        client.EventReceived += (_, args) => eventReceived.TrySetResult(args.Event);
        await client.StartAsync();
        OneBotApiResponse response = await client.CallAsync("get_status");

        OneBotEvent received = await eventReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Bearer reverse-token", await authorization.Task);
        Assert.Equal("10001", await selfId.Task);
        Assert.Equal("Universal", await role.Task);
        Assert.True(response.IsSucceeded);
        Assert.Equal(1700000000, received.Time);
    }

    [Fact]
    public async Task Disconnect_ReconnectsWithBackoff_AndResumesEventDelivery()
    {
        int connections = 0;
        TaskCompletionSource<OneBotEvent> eventReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<int> reconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                int attempt = Interlocked.Increment(ref connections);
                if (attempt == 1)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "retry", CancellationToken.None);
                    return;
                }

                await WebSocketTestHelpers.SendJsonAsync(socket, WebSocketTestHelpers.EventPayload);
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(new OneBotWebSocketOptions
        {
            Uri = KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"),
            InitialReconnectDelay = TimeSpan.FromMilliseconds(20),
            MaxReconnectDelay = TimeSpan.FromMilliseconds(200),
            StableConnectionResetDelay = TimeSpan.FromMinutes(1)
        });
        client.EventReceived += (_, args) => eventReceived.TrySetResult(args.Event);
        client.Connected += (_, args) =>
        {
            if (args.Attempt >= 2)
            {
                reconnected.TrySetResult(args.Attempt);
            }
        };
        await client.StartAsync();

        OneBotEvent received = await eventReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(5)) >= 2);
        Assert.True(Volatile.Read(ref connections) >= 2);
        Assert.Equal("heartbeat", received.Raw.GetProperty("meta_event_type").GetString());
    }

    [Fact]
    public async Task ApiCancellation_FailsOnlyThePendingCall_AndConnectionRemainsUsable()
    {
        TaskCompletionSource firstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                firstRequest.SetResult();
                JsonElement second = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                await WebSocketTestHelpers.SendJsonAsync(socket, new
                {
                    status = "ok",
                    retcode = 0,
                    data = new { online = true },
                    echo = second.GetProperty("echo")
                });
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"));
        await client.StartAsync();
        using CancellationTokenSource cancellation = new();
        Task<OneBotApiResponse> canceledCall = client.CallAsync("slow", cancellationToken: cancellation.Token);
        await firstRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledCall);

        OneBotApiResponse next = await client.CallAsync("get_status").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(next.IsSucceeded);
    }

    [Fact]
    public async Task ApiTimeout_FailsPendingCall_WithoutPoisoningTheConnection()
    {
        TaskCompletionSource firstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                firstRequest.SetResult();
                JsonElement second = await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                await WebSocketTestHelpers.SendJsonAsync(socket, new
                {
                    status = "ok",
                    retcode = 0,
                    data = new { online = true },
                    echo = second.GetProperty("echo")
                });
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
            }));

        await using OneBotWebSocketClient client = new(new OneBotWebSocketOptions
        {
            Uri = KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"),
            ApiTimeout = TimeSpan.FromMilliseconds(100)
        });
        await client.StartAsync();
        Task<OneBotApiResponse> timedOutCall = client.CallAsync("slow");
        await firstRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => timedOutCall);

        OneBotApiResponse next = await client.CallAsync("get_status").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(next.IsSucceeded);
    }

    [Fact]
    public async Task DisposeAsync_FailsPendingCalls_ClosesPeerSocket_AndPreventsRestart()
    {
        TaskCompletionSource requestReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource peerClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            KestrelFixture.MapWebSocket(app, "/ws/api", async (_, socket) =>
            {
                await WebSocketTestHelpers.ReceiveJsonAsync(socket);
                requestReceived.SetResult();
                await WebSocketTestHelpers.WaitForCloseAsync(socket);
                peerClosed.SetResult();
            }));

        OneBotWebSocketClient client = new(KestrelFixture.WebSocketUri(server.BaseAddress, "ws/api"));
        await client.StartAsync();
        Task<OneBotApiResponse> pending = client.CallAsync("slow");
        await requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await client.DisposeAsync();

        await Assert.ThrowsAsync<OneBotWebSocketException>(() => pending);
        await peerClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.StartAsync());
    }

    [Fact]
    public async Task EventOnlyRole_RejectsApiCallsBeforeSending()
    {
        await using OneBotWebSocketClient client = new(new OneBotWebSocketOptions
        {
            Uri = new Uri("ws://127.0.0.1:6700/event"),
            Role = OneBotWebSocketRole.Event
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CallAsync("get_status"));
    }

    public sealed record WebSocketMessageResult([property: System.Text.Json.Serialization.JsonPropertyName("message_id")] int MessageId);
    public sealed record WebSocketValueResult(int Value);
}
