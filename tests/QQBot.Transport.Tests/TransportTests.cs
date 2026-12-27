using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QQBot.OneBot;
using QQBot.Transport;
using Xunit;

namespace QQBot.Transport.Tests;

public sealed class TransportTests
{
    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("Bearer wrong", HttpStatusCode.Forbidden)]
    [InlineData("wrong", HttpStatusCode.Forbidden)]
    public async Task HttpAuthenticationDistinguishesMissingAndInvalidTokens(string? authorization, HttpStatusCode expected)
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler());
        await server.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.BaseAddress + "/get_login_info");
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var client = new HttpClient();
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expected == HttpStatusCode.Unauthorized ? 1401 : 1403,
            document.RootElement.GetProperty("retcode").GetInt32());
    }

    [Fact]
    public async Task HttpGetUsesActionPathAndAcceptsQueryToken()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(request.Params))));
        await server.StartAsync();
        using var client = new HttpClient();
        using var response = await client.GetAsync(server.BaseAddress + "/get_friend_list?user_id=42&access_token=test-only");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("42", document.RootElement.GetProperty("data").GetProperty("user_id").ToString());
        Assert.False(document.RootElement.GetProperty("data").TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task HttpPostUsesActionPathWithDirectJsonParameters()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(request.Params))));
        await server.StartAsync();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-only");
        using var response = await client.PostAsJsonAsync(server.BaseAddress + "/send_private_msg", new
        {
            user_id = 10001,
            message = "hello"
        });
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(10001, document.RootElement.GetProperty("data").GetProperty("user_id").GetInt64());
        Assert.Equal("hello", document.RootElement.GetProperty("data").GetProperty("message").GetString());
    }

    [Fact]
    public async Task CrossSiteOriginAndRebindingHostAreRejected()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}"
        }, new RecordingHandler());
        await server.StartAsync();
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.BaseAddress + "/get_status");
        request.Headers.Host = "attacker.example";
        request.Headers.TryAddWithoutValidation("Origin", "http://attacker.example");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var crossSiteRequest = new HttpRequestMessage(HttpMethod.Get, server.BaseAddress + "/get_status");
        crossSiteRequest.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var crossSiteResponse = await client.SendAsync(crossSiteRequest);
        Assert.Equal(HttpStatusCode.Forbidden, crossSiteResponse.StatusCode);
    }

    [Fact]
    public async Task HttpPostAcceptsUrlEncodedFormParameters()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}"
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(request.Params))));
        await server.StartAsync();
        using var client = new HttpClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_id"] = "123",
            ["message"] = "[CQ:face,id=1]",
            ["auto_escape"] = "false"
        });
        using var response = await client.PostAsync(server.BaseAddress + "/send_private_msg", content);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("[CQ:face,id=1]", document.RootElement.GetProperty("data").GetProperty("message").GetString());
    }

    [Fact]
    public async Task HttpPostAcceptsUrlEncodedParametersAndOmitsToken()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(request.Params))));
        await server.StartAsync();
        using var client = new HttpClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_id"] = "10001",
            ["message"] = "hello + world",
            ["access_token"] = "test-only"
        });
        using var response = await client.PostAsync(server.BaseAddress + "/send_private_msg", content);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("hello + world", document.RootElement.GetProperty("data").GetProperty("message").GetString());
        Assert.False(document.RootElement.GetProperty("data").TryGetProperty("access_token", out _));
    }

    [Fact]
    public async Task HttpRejectsMalformedJsonAndUnsupportedMediaType()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler());
        await server.StartAsync();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-only");
        using var bad = await client.PostAsync(server.BaseAddress + "/send_msg", new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var unsupported = await client.PostAsync(server.BaseAddress + "/send_msg", new StringContent("{}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.NotAcceptable, unsupported.StatusCode);
    }

    [Fact]
    public async Task HttpEnforcesConfiguredBodyLimit()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only",
            MaxRequestBytes = 2048
        }, new RecordingHandler());
        await server.StartAsync();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-only");
        using var response = await client.PostAsync(server.BaseAddress + "/send_msg",
            new StringContent("{\"message\":\"" + new string('x', 4096) + "\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task HandlerFailureRemainsHttp200WithStandardOneBotRetcode()
    {
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler((_, _) => Task.FromResult(OneBotResponse.Fail(1404, "Unknown API"))));
        await server.StartAsync();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-only");
        using var response = await client.GetAsync(server.BaseAddress + "/not_an_action");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
        Assert.Equal(1404, document.RootElement.GetProperty("retcode").GetInt32());
    }

    [Fact]
    public async Task ForwardWebSocketSupportsApiAndEventPushOnTheHttpOrigin()
    {
        await using var source = new TestEventSource();
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler(), source, new WebSocketListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        });
        await server.StartAsync();
        using var socket = await TestAsync.ConnectAsync(TestAsync.WebSocketUri(server.BoundEndpoint), "test-only");
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "meta_event", self_id = 10001L }));
        using var eventDocument = await TestAsync.ReceiveJsonAsync(socket);
        Assert.Equal("meta_event", eventDocument.RootElement.GetProperty("post_type").GetString());
        await TestAsync.SendJsonAsync(socket, new { action = "get_status", echo = new { id = 7 } });
        using var apiDocument = await TestAsync.ReceiveJsonAsync(socket);
        Assert.Equal("ok", apiDocument.RootElement.GetProperty("status").GetString());
        Assert.Equal(7, apiDocument.RootElement.GetProperty("echo").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task ForwardWebSocketBroadcastsToEveryClient()
    {
        await using var source = new TestEventSource();
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler(), source);
        await server.StartAsync();
        using var first = await TestAsync.ConnectAsync(TestAsync.WebSocketUri(server.BoundEndpoint), "test-only");
        using var second = await TestAsync.ConnectAsync(TestAsync.WebSocketUri(server.BoundEndpoint), "test-only");

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", sequence = 9 }));

        using var firstDocument = await TestAsync.ReceiveJsonAsync(first);
        using var secondDocument = await TestAsync.ReceiveJsonAsync(second);
        Assert.Equal(9, firstDocument.RootElement.GetProperty("sequence").GetInt32());
        Assert.Equal(9, secondDocument.RootElement.GetProperty("sequence").GetInt32());
    }

    [Fact]
    public async Task ForwardApiPathDoesNotReceiveEvents()
    {
        await using var source = new TestEventSource();
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler((request, _) => Task.FromResult(OneBotResponse.Ok(null, request.Echo))), source);
        await server.StartAsync();
        using var socket = await TestAsync.ConnectAsync(
            new Uri(TestAsync.WebSocketUri(server.BoundEndpoint), "/api"), "test-only");

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice" }));
        await TestAsync.SendJsonAsync(socket, new { action = "get_status", echo = "api-only" });
        using var response = await TestAsync.ReceiveJsonAsync(socket);
        Assert.Equal("api-only", response.RootElement.GetProperty("echo").GetString());
    }

    [Fact]
    public async Task ForwardEventPathDoesNotAnswerApiRequests()
    {
        await using var source = new TestEventSource();
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler(), source);
        await server.StartAsync();
        using var socket = await TestAsync.ConnectAsync(
            new Uri(TestAsync.WebSocketUri(server.BoundEndpoint), "/event"), "test-only");

        await TestAsync.SendJsonAsync(socket, new { action = "get_status", echo = "must-not-answer" });
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", sequence = 21 }));
        using var response = await TestAsync.ReceiveJsonAsync(socket);
        Assert.Equal("notice", response.RootElement.GetProperty("post_type").GetString());
        Assert.Equal(21, response.RootElement.GetProperty("sequence").GetInt32());
    }

    [Fact]
    public async Task ForwardWebSocketProcessesApiRequestsConcurrently()
    {
        var started = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var source = new TestEventSource();
        await using var server = new OneBotHttpServer(new HttpListenerConfiguration
        {
            Listen = $"http://127.0.0.1:{FreePort()}",
            AccessToken = "test-only"
        }, new RecordingHandler(async (request, cancellationToken) =>
        {
            Interlocked.Increment(ref started);
            await release.Task.WaitAsync(cancellationToken);
            return OneBotResponse.Ok(null, request.Echo);
        }), source);
        await server.StartAsync();
        using var socket = await TestAsync.ConnectAsync(TestAsync.WebSocketUri(server.BoundEndpoint), "test-only");
        try
        {
            await TestAsync.SendJsonAsync(socket, new { action = "get_status", echo = 1 });
            await TestAsync.SendJsonAsync(socket, new { action = "get_status", echo = 2 });
            await TestAsync.WaitUntilAsync(() => Volatile.Read(ref started) == 2, "two concurrent API handlers");
        }
        finally
        {
            release.TrySetResult();
        }
        var echoes = new List<int>();
        for (var i = 0; i < 2; i++)
        {
            using var response = await TestAsync.ReceiveJsonAsync(socket);
            echoes.Add(response.RootElement.GetProperty("echo").GetInt32());
        }
        Assert.Equal(new[] { 1, 2 }, echoes.OrderBy(value => value));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
