using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using QQBot.Sdk.Models;
using Xunit;

namespace QQBot.Sdk.Tests;

public sealed class OneBotApiClientTests
{
    [Fact]
    public async Task Get_SendsTokenActionAndEncodedParameters_AndReturnsStandardResponse()
    {
        TaskCompletionSource<string> authorization = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<JsonElement> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapGet("/get_friend_list", async context =>
            {
                authorization.SetResult(context.Request.Headers.Authorization.ToString());
                received.SetResult(JsonSerializer.SerializeToElement(new
                {
                    action = context.Request.Path.Value,
                    query = context.Request.Query.ToDictionary(pair => pair.Key, pair => pair.Value.ToString())
                }));
                Dictionary<string, object?> response = new()
                {
                    ["status"] = "ok",
                    ["retcode"] = 0,
                    ["data"] = new[] { new { user_id = 10001L, nickname = "好友" } }
                };
                if (context.Request.Query.TryGetValue("echo", out var echo))
                {
                    response["echo"] = echo.ToString();
                }

                await context.Response.WriteAsJsonAsync(response);
            }));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress, "secret-token");
        OneBotApiResponse response = await client.GetAsync(
            "get_friend_list",
            new Dictionary<string, object?>
            {
                ["user_id"] = 10001L,
                ["message"] = "hello 世界 & friends"
            },
            JsonSerializer.SerializeToElement("get-1"));

        JsonElement request = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Bearer secret-token", await authorization.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("/get_friend_list", request.GetProperty("action").GetString());
        Assert.Equal("10001", request.GetProperty("query").GetProperty("user_id").GetString());
        Assert.Equal("hello 世界 & friends", request.GetProperty("query").GetProperty("message").GetString());
        Assert.Equal("get-1", request.GetProperty("query").GetProperty("echo").GetString());
        Assert.True(response.IsSucceeded);
        Assert.False(response.IsAcceptedAsync);
        Assert.Equal(0, response.RetCode);
        Assert.Equal("get-1", response.Echo?.GetString());
        Assert.Equal(10001, response.GetData<Friend[]>()?[0].UserId);
    }

    [Fact]
    public async Task Post_SendsDirectJsonBodyWithTokenEchoAndUnicode()
    {
        TaskCompletionSource<string> contentType = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string> authorization = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<JsonElement> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapPost("/send_private_msg", async context =>
            {
                contentType.SetResult(context.Request.ContentType ?? string.Empty);
                authorization.SetResult(context.Request.Headers.Authorization.ToString());
                using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
                received.SetResult(body.RootElement.Clone());
                await context.Response.WriteAsJsonAsync(new
                {
                    status = "ok",
                    retcode = 0,
                    data = new { message_id = 42 },
                    echo = 123
                });
            }));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress, "secret-token");
        OneBotApiResponse response = await client.PostAsync(
            "send_private_msg",
            new Dictionary<string, object?>
            {
                ["user_id"] = 10001L,
                ["message"] = "你好，OneBot",
                ["auto_escape"] = true
            },
            JsonSerializer.SerializeToElement(123));

        JsonElement body = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("application/json", await contentType.Task, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Bearer secret-token", await authorization.Task);
        Assert.Equal(10001, body.GetProperty("user_id").GetInt64());
        Assert.Equal("你好，OneBot", body.GetProperty("message").GetString());
        Assert.True(body.GetProperty("auto_escape").GetBoolean());
        Assert.Equal(123, body.GetProperty("echo").GetInt32());
        Assert.False(body.TryGetProperty("action", out _));
        Assert.False(body.TryGetProperty("params", out _));
        Assert.Equal(42, response.GetData<MessageResult>()?.MessageId);
        Assert.Equal(123, response.Echo?.GetInt32());
    }

    [Fact]
    public async Task FailedStatus_ThrowsExceptionContainingRetcodeAndOptionalWording()
    {
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapGet("/send_private_msg", () => Results.Json(new
            {
                status = "failed",
                retcode = 100,
                data = (object?)null,
                wording = "invalid user"
            })));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress);
        OneBotApiException exception = await Assert.ThrowsAsync<OneBotApiException>(() =>
            client.GetAsync("send_private_msg", new { user_id = -1 }));

        Assert.Equal(100, exception.RetCode);
        Assert.Equal("invalid user", exception.Wording);
        Assert.Equal(HttpStatusCode.OK, exception.HttpStatusCode);
        Assert.Equal("send_private_msg", exception.Action);
        Assert.Contains("invalid user", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AsyncStatus_IsReturnedAsAcceptedButNeverReportedAsSuccess()
    {
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapPost("/send_private_msg_async", () => Results.Json(new
            {
                status = "async",
                retcode = 1,
                data = (object?)null
            })));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress);
        OneBotApiResponse response = await client.PostAsync("send_private_msg_async");

        Assert.True(response.IsAcceptedAsync);
        Assert.False(response.IsSucceeded);
        Assert.False(response.IsFailed);
        Assert.Equal(1, response.RetCode);
    }

    [Theory]
    [InlineData(400, 1400)]
    [InlineData(401, 1401)]
    [InlineData(403, 1403)]
    [InlineData(404, 1404)]
    public async Task HttpErrors_MapToOneBotRetcodesWithoutPretendingSuccess(int status, int expectedRetCode)
    {
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapGet("/missing", context =>
            {
                context.Response.StatusCode = status;
                return Task.CompletedTask;
            }));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress);
        OneBotApiException exception = await Assert.ThrowsAsync<OneBotApiException>(() =>
            client.GetAsync("missing"));

        Assert.Equal(expectedRetCode, exception.RetCode);
        Assert.Equal((HttpStatusCode)status, exception.HttpStatusCode);
        Assert.Null(exception.Response);
    }

    [Fact]
    public async Task InvalidStatusRetcodeCombination_IsAProtocolError()
    {
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapGet("/get_status", () => Results.Json(new
            {
                status = "ok",
                retcode = 99,
                data = (object?)null
            })));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress);
        await Assert.ThrowsAsync<OneBotProtocolException>(() => client.GetAsync("get_status"));
    }

    [Fact]
    public async Task InjectedHttpClientTimeout_IsHonored()
    {
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using HttpClient http = new(new DelayedHandler(requestStarted)) { Timeout = TimeSpan.FromMilliseconds(150) };
        using OneBotApiClient client = new(http, new Uri("http://127.0.0.1:5700/"));
        Task<OneBotApiResponse> call = client.GetAsync("slow");
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task CallerCancellation_IsHonored()
    {
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using KestrelFixture server = await KestrelFixture.StartAsync(app =>
            app.MapGet("/slow", async context =>
            {
                requestStarted.SetResult();
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            }));

        using HttpClient http = new();
        using OneBotApiClient client = new(http, server.BaseAddress);
        using CancellationTokenSource cancellation = new();
        Task<OneBotApiResponse> call = client.GetAsync("slow", cancellationToken: cancellation.Token);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task Validation_RejectsPathTraversalAndNonJsonParameterObjects()
    {
        using HttpClient http = new();
        using OneBotApiClient client = new(http, new Uri("http://127.0.0.1:5700/"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.GetAsync("../send_msg"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.PostAsync("send_msg", "not an object"));
    }

    public sealed record Friend([property: JsonPropertyName("user_id")] long UserId, string Nickname);
    public sealed record MessageResult([property: JsonPropertyName("message_id")] int MessageId);

    private sealed class DelayedHandler(TaskCompletionSource requestStarted) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requestStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The handler delay completed unexpectedly.");
        }
    }
}
