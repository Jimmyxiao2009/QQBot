using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QQBot.OneBot.Operations;
using Xunit;

namespace QQBot.OneBot.Tests;

public sealed class AsyncDispatcherTests
{
    [Fact]
    public async Task Async_WithQueue_ReturnsAsyncEchoAndDefersHostWork()
    {
        var operations = new AsyncRecordingOperations();
        var queue = new RecordingBackgroundQueue();
        using var cancellation = new CancellationTokenSource();
        var request = Request("send_private_msg_async", "{\"user_id\":123,\"message\":\"hello\"}",
            """{"sequence":9,"kind":"async"}""", cancellation.Token);

        var response = await new OneBotApiDispatcher(operations, queue).HandleAsync(request);

        Assert.Equal("async", response.Status);
        Assert.Equal(1, response.Retcode);
        Assert.Null(response.Data);
        Assert.Equal(string.Empty, response.Wording);
        Assert.True(response.HasEcho);
        Assert.Equal(9, response.Echo!.Value.GetProperty("sequence").GetInt32());
        Assert.Empty(operations.Calls);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal(cancellation.Token, entry.CancellationToken);

        await entry.Work(CancellationToken.None);

        Assert.Equal("send_private_msg", Assert.Single(operations.Calls));
    }

    [Fact]
    public async Task Async_AllPublicBaseActionsCanBeValidatedAndQueued()
    {
        var operations = new AsyncRecordingOperations();
        var queue = new RecordingBackgroundQueue();
        var dispatcher = new OneBotApiDispatcher(operations, queue);

        foreach (var (action, parameters) in OneBotTestData.MinimalParams)
        {
            var response = await dispatcher.HandleAsync(Request(action + "_async", parameters, "null"));
            Assert.Equal("async", response.Status);
            Assert.Equal(1, response.Retcode);
            Assert.Null(response.Data);
            Assert.True(response.HasEcho);
            Assert.Equal(JsonValueKind.Null, response.Echo!.Value.ValueKind);
        }

        Assert.Equal(OneBotTestData.ExpectedActions.Length, queue.Entries.Count);
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task Async_NoQueueFailsExplicitlyWithoutSynchronousExecution()
    {
        var operations = new AsyncRecordingOperations();

        var response = await new OneBotApiDispatcher(operations)
            .HandleAsync(Request("send_private_msg_async", "{\"user_id\":123,\"message\":\"hello\"}", "42"));

        AssertFailure(response, OneBotRetCodes.UnsupportedApi);
        Assert.Contains("background queue", response.Wording, StringComparison.Ordinal);
        Assert.Equal(42, response.Echo!.Value.GetInt32());
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task Async_ValidationRunsBeforeQueueAndPreservesEchoOnFailure()
    {
        var operations = new AsyncRecordingOperations();
        var queue = new RecordingBackgroundQueue();

        var response = await new OneBotApiDispatcher(operations, queue)
            .HandleAsync(Request("send_private_msg_async", "{\"user_id\":123}", """{"invalid":true}"""));

        AssertFailure(response, OneBotRetCodes.InvalidRequest);
        Assert.True(response.Echo!.Value.GetProperty("invalid").GetBoolean());
        Assert.Empty(queue.Entries);
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task Async_UnknownBaseActionDoesNotEnqueue()
    {
        var queue = new RecordingBackgroundQueue();

        var response = await new OneBotApiDispatcher(new AsyncRecordingOperations(), queue)
            .HandleAsync(Request("not_a_real_api_async", "{}"));

        AssertFailure(response, OneBotRetCodes.UnsupportedApi);
        Assert.Empty(queue.Entries);
    }

    [Fact]
    public async Task RateLimited_RemainsUnsupportedEvenWhenQueueExists()
    {
        var operations = new AsyncRecordingOperations();
        var queue = new RecordingBackgroundQueue();

        var response = await new OneBotApiDispatcher(operations, queue)
            .HandleAsync(Request("send_private_msg_rate_limited", "{\"user_id\":123,\"message\":\"hello\"}"));

        AssertFailure(response, OneBotRetCodes.UnsupportedApi);
        Assert.Contains("_rate_limited", response.Wording, StringComparison.Ordinal);
        Assert.Empty(queue.Entries);
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task Async_QueueCancellationIsPropagated()
    {
        using var cancellation = new CancellationTokenSource();
        var queue = new CancellingBackgroundQueue(cancellation);
        var request = Request("send_private_msg_async", "{\"user_id\":123,\"message\":\"hello\"}",
            cancellationToken: cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OneBotApiDispatcher(new AsyncRecordingOperations(), queue).HandleAsync(request).AsTask());
    }

    [Fact]
    public async Task Async_QueuedWorkReceivesExecutionCancellationToken()
    {
        var operations = new AsyncRecordingOperations();
        var queue = new RecordingBackgroundQueue();
        var response = await new OneBotApiDispatcher(operations, queue)
            .HandleAsync(Request("send_private_msg_async", "{\"user_id\":123,\"message\":\"hello\"}"));
        Assert.Equal("async", response.Status);
        using var execution = new CancellationTokenSource();
        execution.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            queue.Entries[0].Work(execution.Token));

        Assert.Empty(operations.Calls);
    }

    private static OneBotRequest Request(string action, string parameters, string? echoJson = null,
        CancellationToken cancellationToken = default) =>
        OneBotRequestParser.Parse("{\"action\":" + JsonSerializer.Serialize(action) + ",\"params\":" + parameters +
            (echoJson is null ? string.Empty : ",\"echo\":" + echoJson) + "}", cancellationToken);

    private static void AssertFailure(OneBotResponse response, int retcode)
    {
        Assert.Equal("failed", response.Status);
        Assert.Equal(retcode, response.Retcode);
        Assert.Null(response.Data);
        Assert.False(string.IsNullOrWhiteSpace(response.Wording));
    }

    private sealed class AsyncRecordingOperations : UnsupportedOneBotOperations
    {
        public List<string> Calls { get; } = new();

        public override ValueTask<JsonElement?> SendPrivateMsgAsync(OneBotSendMessageParameters parameters, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(nameof(SendPrivateMsgAsync));
            return ValueTask.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { message_id = 101L }));
        }
    }

    private sealed class RecordingBackgroundQueue : IOneBotBackgroundQueue
    {
        public List<(Func<CancellationToken, Task> Work, CancellationToken CancellationToken)> Entries { get; } = new();

        public ValueTask EnqueueAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entries.Add((work, cancellationToken));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CancellingBackgroundQueue : IOneBotBackgroundQueue
    {
        private readonly CancellationTokenSource _cancellation;

        public CancellingBackgroundQueue(CancellationTokenSource cancellation) => _cancellation = cancellation;

        public ValueTask EnqueueAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            _cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }
}
