using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using QQBot.Transport;
using Xunit;

namespace QQBot.Transport.Tests;

public sealed class HttpPostTransportTests
{
    [Fact]
    public async Task PostUsesOneBotHmacSha1AndSelfId()
    {
        var received = new TaskCompletionSource<(string Signature, byte[] Body, string SelfId)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await TestKestrelServer.StartAsync(app =>
        {
            app.MapPost("/", async context =>
            {
                using var buffer = new MemoryStream();
                await context.Request.Body.CopyToAsync(buffer);
                received.TrySetResult((context.Request.Headers["X-Signature"].ToString(),
                    buffer.ToArray(), context.Request.Headers["X-Self-ID"].ToString()));
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            });
        });
        await using var source = new TestEventSource();
        await using var endpoint = new HttpPostEventEndpoint(new HttpPostConfiguration
        {
            Url = server.BaseAddress,
            Secret = "test-only",
            MaxRetries = 0
        }, source);
        await endpoint.StartAsync();

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", self_id = 10001L }));
        var actual = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SignatureTest.Sha1("test-only", actual.Body), actual.Signature);
        Assert.StartsWith("sha1=", actual.Signature);
        Assert.Equal(40, actual.Signature["sha1=".Length..].Length);
        Assert.Equal("10001", actual.SelfId);
    }

    [Theory]
    [InlineData(StatusCodes.Status500InternalServerError)]
    [InlineData(StatusCodes.Status429TooManyRequests)]
    public async Task TransientStatusIsRetriedAndThenSucceeds(int statusCode)
    {
        var attempts = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await TestKestrelServer.StartAsync(app =>
        {
            app.MapPost("/", context =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                context.Response.StatusCode = attempt == 1 ? statusCode : StatusCodes.Status204NoContent;
                return Task.CompletedTask;
            });
        });
        await using var source = new TestEventSource();
        var states = new RecordingStateSink();
        await using var endpoint = new HttpPostEventEndpoint(new HttpPostConfiguration
        {
            Url = server.BaseAddress,
            MaxRetries = 2
        }, source, stateSink: states);
        await endpoint.StartAsync();

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice" }));
        await TestAsync.WaitUntilAsync(() => states.States.Any(state => state.Kind == "http-post" && state.Connected),
            "successful retry");
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task PermanentFailureIsNotRetriedAndDoesNotStopLaterEvents()
    {
        var attempts = 0;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await TestKestrelServer.StartAsync(app =>
        {
            app.MapPost("/", async context =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                context.Response.StatusCode = attempt == 1
                    ? StatusCodes.Status400BadRequest
                    : StatusCodes.Status204NoContent;
                if (attempt > 1) failed.TrySetResult();
            });
        });
        await using var source = new TestEventSource();
        var states = new RecordingStateSink();
        await using var endpoint = new HttpPostEventEndpoint(new HttpPostConfiguration
        {
            Url = server.BaseAddress,
            MaxRetries = 3
        }, source, stateSink: states);
        await endpoint.StartAsync();

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", sequence = 1 }));
        await TestAsync.WaitUntilAsync(() => states.States.Any(state => state.Kind == "http-post" && !state.Connected),
            "permanent failure");
        await TestAsync.WaitUntilAsync(() => states.States.Any(state => state.Kind == "http-post" && state.Connected),
            "second delivery");
        // A second event verifies a permanent failure does not cancel the consumer.
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", sequence = 2 }));
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task QuickOperationIsParsedAndMalformedResponseDoesNotStopDelivery()
    {
        var attempts = 0;
        await using var server = await TestKestrelServer.StartAsync(app =>
        {
            app.MapPost("/", async context =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                context.Response.StatusCode = StatusCodes.Status200OK;
                await context.Response.WriteAsync(attempt == 1 ? "{\"reply\":\"hello\"}" : "{");
            });
        });
        await using var source = new TestEventSource();
        var quick = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var states = new RecordingStateSink();
        await using var endpoint = new HttpPostEventEndpoint(new HttpPostConfiguration
        {
            Url = server.BaseAddress,
            MaxRetries = 0
        }, source, new QuickHandler((_, operation, _) =>
        {
            quick.TrySetResult(operation.Clone());
            return Task.FromResult<JsonElement?>(null);
        }), states);
        await endpoint.StartAsync();

        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "message" }));
        var operation = await quick.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("hello", operation.GetProperty("reply").GetString());
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice" }));
        await TestAsync.WaitUntilAsync(() => states.States.Any(state => state.Kind == "http-post-quick-operation"),
            "quick-operation failure isolation");
        await source.PublishAsync(JsonSerializer.SerializeToElement(new { post_type = "notice", sequence = 3 }));
        await TestAsync.WaitUntilAsync(() => Volatile.Read(ref attempts) >= 3, "delivery after malformed quick operation");
    }

    private sealed class QuickHandler(Func<JsonElement, JsonElement, CancellationToken, Task<JsonElement?>> handle)
        : IOneBotQuickOperationHandler
    {
        public Task<JsonElement?> HandleAsync(JsonElement eventPayload, JsonElement quickOperation, CancellationToken cancellationToken) =>
            handle(eventPayload, quickOperation, cancellationToken);
    }
}
