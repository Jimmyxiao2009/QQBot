using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QQBot.OneBot.Api;
using QQBot.OneBot.Operations;
using Xunit;

namespace QQBot.OneBot.Tests;

public sealed class DispatcherTests
{
    [Fact]
    public async Task NullOperations_AllValidActionsFailExplicitlyWith1400AndNoData()
    {
        var dispatcher = new OneBotApiDispatcher();
        foreach (var (action, parameters) in OneBotTestData.MinimalParams)
        {
            var request = Request(action, parameters, """{"trace":"null-host"}""");
            var response = await dispatcher.HandleAsync(request);

            AssertFailure(response, OneBotRetCodes.UnsupportedApi, expectedEcho: request.Echo);
            Assert.Null(response.Data);
            Assert.Contains(action, response.Wording, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DispatcherUnavailable_DefaultOperationsFailForEveryActionWithoutFakeData()
    {
        var dispatcher = new OneBotApiDispatcher(new DefaultUnsupportedOperations());
        foreach (var (action, parameters) in OneBotTestData.MinimalParams)
        {
            var response = await dispatcher.HandleAsync(Request(action, parameters));

            AssertFailure(response, OneBotRetCodes.UnsupportedApi);
            Assert.Null(response.Data);
            Assert.Contains("has not implemented", response.Wording, StringComparison.Ordinal);
            Assert.Equal(4, response.ToJsonElement().EnumerateObject().Count());
        }
    }

    [Theory]
    [InlineData("not_a_real_api", "{}")]
    [InlineData("send_private_msg_async", "{\"user_id\":1,\"message\":\"hi\"}")]
    [InlineData("send_private_msg_rate_limited", "{\"user_id\":1,\"message\":\"hi\"}")]
    [InlineData("SEND_PRIVATE_MSG", "{\"user_id\":1,\"message\":\"hi\"}")]
    public async Task UnknownAndQueuedActionsFailWith1400(string action, string parameters)
    {
        var response = await new OneBotApiDispatcher(new RecordingOneBotOperations())
            .HandleAsync(Request(action, parameters, """{"request":7}"""));

        AssertFailure(response, OneBotRetCodes.UnsupportedApi, expectedEcho: Json("{\"request\":7}"));
        Assert.Null(response.Data);
    }

    [Theory]
    [InlineData("send_private_msg", "{}")]
    [InlineData("send_private_msg", "{\"user_id\":0,\"message\":\"hi\"}")]
    [InlineData("send_private_msg", "{\"user_id\":1,\"message\":\"hi\",\"auto_escape\":\"yes\"}")]
    [InlineData("get_login_info", "{\"unknown\":1}")]
    [InlineData("set_group_kick", "{\"group_id\":2,\"user_id\":1,\"reject_add_request\":1}")]
    [InlineData("get_image", "{\"file\":\"http://127.0.0.1/a.png\"}")]
    public async Task ValidationFailuresPreventHostInvocation(string action, string parameters)
    {
        var operations = new RecordingOneBotOperations();
        var response = await new OneBotApiDispatcher(operations).HandleAsync(Request(action, parameters, "42"));

        var expectedCode = action == "get_image" ? 1501 : OneBotRetCodes.InvalidRequest;
        AssertFailure(response, expectedCode, expectedEcho: Json("42"));
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task RecordingOperations_ReturnHostDataAndEchoForSendPrivate()
    {
        var operations = new RecordingOneBotOperations();
        using var cancellation = new CancellationTokenSource();
        var request = Request("send_private_msg", "{\"user_id\":123,\"message\":\"hello\"}",
            """{"kind":"private","sequence":9}""", cancellation.Token);
        var response = await new OneBotApiDispatcher(operations).HandleAsync(request);

        Assert.Equal("ok", response.Status);
        Assert.Equal(0, response.Retcode);
        Assert.Equal(string.Empty, response.Wording);
        Assert.Equal(101, response.Data!.Value.GetProperty("message_id").GetInt32());
        Assert.True(response.HasEcho);
        Assert.Equal(9, response.Echo!.Value.GetProperty("sequence").GetInt32());
        Assert.Equal("send_private_msg", Assert.Single(operations.Calls));
        var parameters = Assert.IsType<OneBotSendMessageParameters>(operations.LastParameters);
        Assert.Equal("private", parameters.MessageType);
        Assert.Equal(123, parameters.UserId);
        Assert.Null(parameters.GroupId);
        Assert.False(parameters.AutoEscape);
        Assert.Equal("hello", Assert.Single(parameters.Segments).GetString("text"));
        Assert.Equal(cancellation.Token, operations.LastCancellationToken);
    }

    [Fact]
    public async Task RecordingOperations_ReturnLoginInfoData()
    {
        var operations = new RecordingOneBotOperations();
        var response = await new OneBotApiDispatcher(operations).HandleAsync(Request("get_login_info", "{}", "null"));

        Assert.Equal("ok", response.Status);
        Assert.Equal(0, response.Retcode);
        Assert.Equal(9007199254740993L, response.Data!.Value.GetProperty("user_id").GetInt64());
        Assert.Equal("test-bot", response.Data.Value.GetProperty("nickname").GetString());
        Assert.True(response.HasEcho);
        Assert.Equal(JsonValueKind.Null, response.Echo!.Value.ValueKind);
        Assert.Equal("get_login_info", Assert.Single(operations.Calls));
    }

    [Fact]
    public async Task RecordingOperations_SetGroupKickUsesDefaultsAndReturnsNullData()
    {
        var operations = new RecordingOneBotOperations();
        var response = await new OneBotApiDispatcher(operations)
            .HandleAsync(Request("set_group_kick", "{\"group_id\":456,\"user_id\":789}"));

        Assert.Equal("ok", response.Status);
        Assert.Equal(0, response.Retcode);
        Assert.Null(response.Data);
        Assert.False(response.HasEcho);
        Assert.Equal("set_group_kick", Assert.Single(operations.Calls));
        var parameters = Assert.IsType<OneBotGroupKickParameters>(operations.LastParameters);
        Assert.Equal(456, parameters.GroupId);
        Assert.Equal(789, parameters.UserId);
        Assert.False(parameters.RejectAddRequest);
    }

    [Fact]
    public async Task RecordingOperations_SetGroupAdminPreservesRequiredUserId()
    {
        var operations = new RecordingOneBotOperations();
        var response = await new OneBotApiDispatcher(operations)
            .HandleAsync(Request("set_group_admin", "{\"group_id\":456,\"user_id\":789,\"enable\":false}"));

        Assert.Equal("ok", response.Status);
        Assert.Equal("set_group_admin", Assert.Single(operations.Calls));
        var parameters = Assert.IsType<OneBotGroupAdminParameters>(operations.LastParameters);
        Assert.Equal(456, parameters.GroupId);
        Assert.Equal(789, parameters.UserId);
        Assert.False(parameters.Enable);
    }

    [Fact]
    public async Task AnonymousFlagAliasIsForwardedAsCanonicalDtoValue()
    {
        var operations = new RecordingOneBotOperations();
        var response = await new OneBotApiDispatcher(operations).HandleAsync(Request("set_group_anonymous_ban",
            "{\"group_id\":2,\"flag\":\"legacy\",\"duration\":60}"));

        Assert.Equal("ok", response.Status);
        var parameters = Assert.IsType<OneBotAnonymousBanParameters>(operations.LastParameters);
        Assert.Equal(2, parameters.GroupId);
        Assert.Equal("legacy", parameters.AnonymousFlag);
        Assert.Null(parameters.Anonymous);
        Assert.Equal(60, parameters.Duration);
    }

    [Fact]
    public async Task AnonymousObjectSuppressesFlagAtHostBoundary()
    {
        var operations = new RecordingOneBotOperations();
        var response = await new OneBotApiDispatcher(operations).HandleAsync(Request("set_group_anonymous_ban",
            "{\"group_id\":2,\"anonymous\":{\"id\":7,\"name\":\"n\"},\"anonymous_flag\":\"ignored\"}"));

        Assert.Equal("ok", response.Status);
        var parameters = Assert.IsType<OneBotAnonymousBanParameters>(operations.LastParameters);
        Assert.NotNull(parameters.Anonymous);
        Assert.Equal(7, parameters.Anonymous!.Value.GetProperty("id").GetInt64());
        Assert.Null(parameters.AnonymousFlag);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1400)]
    [InlineData(1401)]
    [InlineData(1500)]
    [InlineData(1501)]
    [InlineData(2000)]
    [InlineData(2345)]
    public async Task OneBotOperationExceptionRetcodeIsPreserved(int retcode)
    {
        var operations = new ThrowingOneBotOperations(new OneBotOperationException(retcode, "host rejection"));
        var response = await new OneBotApiDispatcher(operations)
            .HandleAsync(Request("get_login_info", "{}", """{"error":"expected"}"""));

        AssertFailure(response, retcode, "host rejection", Json("{\"error\":\"expected\"}"));
        Assert.Null(response.Data);
    }

    [Fact]
    public async Task UnexpectedHostExceptionBecomes2000WithoutLeakingDetails()
    {
        var operations = new ThrowingOneBotOperations(new InvalidOperationException("secret connection string"));
        var response = await new OneBotApiDispatcher(operations).HandleAsync(Request("get_login_info", "{}"));

        AssertFailure(response, OneBotRetCodes.InternalError, "The OneBot operation failed unexpectedly.");
        Assert.DoesNotContain("secret", response.Wording, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestCancellationIsRethrownRatherThanConvertedToFailure()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var operations = new RecordingOneBotOperations();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OneBotApiDispatcher(operations).HandleAsync(Request("get_login_info", "{}", cancellationToken: cancellation.Token)).AsTask());
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task HandleCancellationTokenIsRethrownBeforeInvocation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var operations = new RecordingOneBotOperations();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OneBotApiDispatcher(operations).HandleAsync(Request("get_login_info", "{}"), cancellation.Token).AsTask());
        Assert.Empty(operations.Calls);
    }

    [Fact]
    public async Task CancellationRaisedByHostIsRethrown()
    {
        using var cancellation = new CancellationTokenSource();
        var operations = new CancellingOneBotOperations(cancellation);
        var request = Request("get_login_info", "{}", cancellationToken: cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OneBotApiDispatcher(operations).HandleAsync(request).AsTask());
        Assert.Equal("get_login_info", Assert.Single(operations.Calls));
    }

    [Fact]
    public async Task OperationCanceledExceptionWithoutRequestedCancellationBecomesInternalError()
    {
        var operations = new ThrowingOneBotOperations(new OperationCanceledException("host timeout"));
        var response = await new OneBotApiDispatcher(operations).HandleAsync(Request("get_login_info", "{}"));

        AssertFailure(response, OneBotRetCodes.InternalError, "The OneBot operation failed unexpectedly.");
    }

    [Fact]
    public async Task RestartReturnsAsyncEnvelopeInsteadOfSynchronousOk()
    {
        var operations = new RestartOneBotOperations();
        var response = await new OneBotApiDispatcher(operations)
            .HandleAsync(Request("set_restart", "{\"delay\":25}", """{"restart":true}"""));

        Assert.Equal("async", response.Status);
        Assert.Equal(1, response.Retcode);
        Assert.Null(response.Data);
        Assert.Equal(string.Empty, response.Wording);
        Assert.True(response.HasEcho);
        Assert.True(response.Echo!.Value.GetProperty("restart").GetBoolean());
        var parameters = Assert.IsType<OneBotRestartParameters>(operations.LastParameters);
        Assert.Equal(25, parameters.Delay);
        var json = response.ToJsonElement();
        Assert.Equal(5, json.EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
    }

    [Fact]
    public async Task NullRequestIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            new OneBotApiDispatcher().HandleAsync(null!).AsTask());
    }

    private static void AssertFailure(OneBotResponse response, int retcode, string? wording = null, JsonElement? expectedEcho = null)
    {
        Assert.Equal("failed", response.Status);
        Assert.Equal(retcode, response.Retcode);
        Assert.Null(response.Data);
        Assert.False(string.IsNullOrWhiteSpace(response.Wording));
        if (wording is not null) Assert.Equal(wording, response.Wording);
        if (expectedEcho.HasValue)
        {
            Assert.True(response.HasEcho);
            Assert.Equal(expectedEcho.Value.GetRawText(), response.Echo!.Value.GetRawText());
        }
    }

    private static OneBotRequest Request(string action, string parameters, string? echoJson = null,
        CancellationToken cancellationToken = default) =>
        OneBotRequestParser.Parse("{\"action\":" + JsonSerializer.Serialize(action) + ",\"params\":" + parameters +
            (echoJson is null ? string.Empty : ",\"echo\":" + echoJson) + "}", cancellationToken);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed class RecordingOneBotOperations : UnsupportedOneBotOperations
    {
        public List<string> Calls { get; } = new();
        public object? LastParameters { get; private set; }
        public CancellationToken LastCancellationToken { get; private set; }

        public override ValueTask<JsonElement?> SendPrivateMsgAsync(OneBotSendMessageParameters parameters, CancellationToken cancellationToken)
        {
            Calls.Add(nameof(SendPrivateMsgAsync));
            LastParameters = parameters;
            LastCancellationToken = cancellationToken;
            return ValueTask.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { message_id = 101 }));
        }

        public override ValueTask<JsonElement?> GetLoginInfoAsync(CancellationToken cancellationToken)
        {
            Calls.Add(nameof(GetLoginInfoAsync));
            LastCancellationToken = cancellationToken;
            return ValueTask.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new
            {
                user_id = 9007199254740993L,
                nickname = "test-bot"
            }));
        }

        public override ValueTask<JsonElement?> SetGroupKickAsync(OneBotGroupKickParameters parameters, CancellationToken cancellationToken)
        {
            Calls.Add(nameof(SetGroupKickAsync));
            LastParameters = parameters;
            LastCancellationToken = cancellationToken;
            return ValueTask.FromResult<JsonElement?>(null);
        }

        public override ValueTask<JsonElement?> SetGroupAdminAsync(OneBotGroupAdminParameters parameters, CancellationToken cancellationToken)
        {
            Calls.Add(nameof(SetGroupAdminAsync));
            LastParameters = parameters;
            LastCancellationToken = cancellationToken;
            return ValueTask.FromResult<JsonElement?>(null);
        }

        public override ValueTask<JsonElement?> SetGroupAnonymousBanAsync(OneBotAnonymousBanParameters parameters, CancellationToken cancellationToken)
        {
            Calls.Add(nameof(SetGroupAnonymousBanAsync));
            LastParameters = parameters;
            LastCancellationToken = cancellationToken;
            return ValueTask.FromResult<JsonElement?>(null);
        }
    }

    private sealed class ThrowingOneBotOperations : UnsupportedOneBotOperations
    {
        private readonly Exception _exception;

        public ThrowingOneBotOperations(Exception exception) => _exception = exception;

        public override ValueTask<JsonElement?> GetLoginInfoAsync(CancellationToken cancellationToken) =>
            ValueTask.FromException<JsonElement?>(_exception);
    }

    private sealed class CancellingOneBotOperations : UnsupportedOneBotOperations
    {
        private readonly CancellationTokenSource _cancellation;

        public CancellingOneBotOperations(CancellationTokenSource cancellation) => _cancellation = cancellation;
        public List<string> Calls { get; } = new();

        public override ValueTask<JsonElement?> GetLoginInfoAsync(CancellationToken cancellationToken)
        {
            Calls.Add(nameof(GetLoginInfoAsync));
            _cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<JsonElement?>(null);
        }
    }

    private sealed class RestartOneBotOperations : UnsupportedOneBotOperations
    {
        public object? LastParameters { get; private set; }

        public override ValueTask<JsonElement?> SetRestartAsync(OneBotRestartParameters parameters, CancellationToken cancellationToken)
        {
            LastParameters = parameters;
            return ValueTask.FromResult<JsonElement?>(null);
        }
    }
}

public sealed class RequestParserTests
{
    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"action\":")]
    [InlineData("{\"action\":\"get_login_info\",}")]
    [InlineData("not json")]
    public void MalformedJsonIsInvalidRequest(string json) => AssertInvalid(json);

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("\"get_login_info\"")]
    public void RootMustBeAnObject(string json) => AssertInvalid(json);

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"action\":null}")]
    [InlineData("{\"action\":42}")]
    [InlineData("{\"action\":\"\"}")]
    [InlineData("{\"action\":\"   \"}")]
    [InlineData("{\"params\":{}}")]
    public void NonEmptyStringActionIsRequired(string json) => AssertInvalid(json);

    [Theory]
    [InlineData("{\"action\":\"get_login_info\",\"action\":\"get_status\"}")]
    [InlineData("{\"action\":\"get_login_info\",\"params\":{\"x\":1,\"x\":2}}")]
    [InlineData("{\"action\":\"get_login_info\",\"params\":{\"nested\":[{\"x\":1,\"x\":2}]}}")]
    public void DuplicateJsonNamesAreRejectedAtEveryDepth(string json) => AssertInvalid(json);

    [Theory]
    [InlineData("extra")]
    [InlineData("Action")]
    [InlineData("Params")]
    [InlineData("Echo")]
    public void UnknownEnvelopeFieldsAreRejected(string field) =>
        AssertInvalid("{\"action\":\"get_login_info\",\"" + field + "\":null}");

    [Fact]
    public void OmittedParamsDefaultToAnEmptyObject()
    {
        var request = OneBotRequestParser.Parse("{\"action\":\"get_login_info\"}");

        Assert.Equal("get_login_info", request.Action);
        Assert.Equal(JsonValueKind.Object, request.Params.ValueKind);
        Assert.Equal(0, request.Params.EnumerateObject().Count());
        Assert.False(request.HasEcho);
        Assert.Null(request.Echo);
    }

    [Fact]
    public void ParamsAndEchoRemainUsableAfterParserDocumentIsDisposed()
    {
        var request = OneBotRequestParser.Parse("""
            {"action":"get_login_info","params":{"nested":{"value":1}},"echo":{"nested":[1,{"ok":true}]}}
            """);

        Assert.Equal(1, request.Params.GetProperty("nested").GetProperty("value").GetInt32());
        Assert.True(request.HasEcho);
        Assert.True(request.Echo!.Value.GetProperty("nested")[1].GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("true")]
    [InlineData("[1,2]")]
    [InlineData("{\"nested\":{\"ok\":true}}")]
    public void AnyEchoValueIsPreservedIncludingExplicitNull(string echoJson)
    {
        var request = OneBotRequestParser.Parse("{\"action\":\"get_login_info\",\"echo\":" + echoJson + "}");
        var expected = Json(echoJson);

        Assert.True(request.HasEcho);
        Assert.NotNull(request.Echo);
        Assert.Equal(expected.GetRawText(), request.Echo!.Value.GetRawText());
    }

    [Fact]
    public void ParamsShapeIsLeftForApiValidation()
    {
        var request = OneBotRequestParser.Parse("{\"action\":\"get_login_info\",\"params\":[]}");
        Assert.Equal(JsonValueKind.Array, request.Params.ValueKind);
    }

    [Fact]
    public void CancellationTokenIsCarriedByRequest()
    {
        using var cancellation = new CancellationTokenSource();
        var request = OneBotRequestParser.Parse("{\"action\":\"get_login_info\"}", cancellation.Token);
        Assert.Equal(cancellation.Token, request.CancellationToken);
    }

    [Fact]
    public void PreCancelledParseThrows()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            OneBotRequestParser.Parse("{\"action\":\"get_login_info\"}", cancellation.Token));
    }

    [Fact]
    public void NullJsonIsRejected() =>
        Assert.Throws<ArgumentNullException>(() => OneBotRequestParser.Parse(null!));

    [Fact]
    public void RequestOverEightMiBIsRejectedBeforeJsonParsing()
    {
        var json = "{\"action\":\"get_login_info\",\"params\":{\"text\":\"" + new string('x', OneBotRequestParser.MaximumRequestBytes) + "\"}}";
        var exception = Assert.Throws<ApiValidationException>(() => OneBotRequestParser.Parse(json));
        Assert.Equal(OneBotRetCodes.InvalidRequest, exception.Retcode);
        Assert.Contains("size limit", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeeplyNestedJsonIsRejected()
    {
        var json = "{\"action\":\"get_login_info\",\"params\":" + new string('[', 70) + "0" + new string(']', 70) + "}";
        var exception = Assert.Throws<ApiValidationException>(() => OneBotRequestParser.Parse(json));
        Assert.Equal(OneBotRetCodes.InvalidRequest, exception.Retcode);
    }

    private static void AssertInvalid(string json)
    {
        var exception = Assert.Throws<ApiValidationException>(() => OneBotRequestParser.Parse(json));
        Assert.Equal(OneBotRetCodes.InvalidRequest, exception.Retcode);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

public sealed class ResponseEnvelopeTests
{
    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    [Fact]
    public void OkSerializesAllRequiredFieldsAndOmitsAbsentEcho()
    {
        var response = OneBotResponse.Ok(Json("{\"message_id\":1}"));
        var json = response.ToJsonElement();

        Assert.Equal("ok", response.Status);
        Assert.Equal(0, response.Retcode);
        Assert.Equal(string.Empty, response.Wording);
        Assert.Equal(4, json.EnumerateObject().Count());
        Assert.Equal("ok", json.GetProperty("status").GetString());
        Assert.Equal(0, json.GetProperty("retcode").GetInt32());
        Assert.Equal(1, json.GetProperty("data").GetProperty("message_id").GetInt32());
        Assert.Equal(string.Empty, json.GetProperty("wording").GetString());
        Assert.False(json.TryGetProperty("echo", out _));
    }

    [Fact]
    public void OkWritesNullDataAndExplicitNullEchoWhenPresent()
    {
        var json = OneBotResponse.Ok(echo: null, hasEcho: true).ToJsonElement();

        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        Assert.True(json.TryGetProperty("echo", out var echo));
        Assert.Equal(JsonValueKind.Null, echo.ValueKind);
    }

    [Fact]
    public void OkPreservesObjectEcho()
    {
        var echo = Json("{\"sequence\":3,\"tags\":[\"a\",\"b\"]}");
        var json = OneBotResponse.Ok(Json("null"), echo, hasEcho: true).ToJsonElement();

        Assert.Equal(echo.GetRawText(), json.GetProperty("echo").GetRawText());
    }

    [Fact]
    public void AsyncOkForcesAsyncStatusRetcodeOneAndNullData()
    {
        var response = OneBotResponse.Ok(Json("{\"ignored\":true}"), status: "async");
        var json = response.ToJsonElement();

        Assert.Equal("async", response.Status);
        Assert.Equal(1, response.Retcode);
        Assert.Null(response.Data);
        Assert.Equal("async", json.GetProperty("status").GetString());
        Assert.Equal(1, json.GetProperty("retcode").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
    }

    [Fact]
    public void OkRejectsUnknownStatus()
    {
        Assert.Throws<ArgumentException>(() => OneBotResponse.Ok(status: "failed"));
    }

    [Theory]
    [InlineData(1000, "invalid")]
    [InlineData(1400, "unsupported")]
    [InlineData(1500, "failed")]
    [InlineData(2000, "internal")]
    public void FailSerializesFailedStatusAndNeverCarriesData(int retcode, string wording)
    {
        var echo = Json("{\"id\":1}");
        var response = OneBotResponse.Fail(retcode, wording, echo, hasEcho: true);
        var json = response.ToJsonElement();

        Assert.Equal("failed", response.Status);
        Assert.Equal(retcode, response.Retcode);
        Assert.Null(response.Data);
        Assert.Equal(wording, response.Wording);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        Assert.Equal(echo.GetRawText(), json.GetProperty("echo").GetRawText());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FailSuppliesFallbackWording(string? wording)
    {
        var response = OneBotResponse.Fail(OneBotRetCodes.OperationFailed, wording!);
        Assert.Equal("OneBot operation failed", response.Wording);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FailRejectsSuccessRetcodes(int retcode) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => OneBotResponse.Fail(retcode, "bad"));

    [Fact]
    public void OperationExceptionRejectsZeroAndMarksOnly1400AsUnsupported()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OneBotOperationException(0, "bad"));
        Assert.True(OneBotOperationException.Unsupported("unsupported").IsUnsupported);
        Assert.False(new OneBotOperationException(1500, "failed").IsUnsupported);
        var inner = new InvalidOperationException("cause");
        var exception = OneBotOperationException.Unsupported("unsupported", inner);
        Assert.Equal(1400, exception.Retcode);
        Assert.Same(inner, exception.InnerException);
    }
}

internal sealed class DefaultUnsupportedOperations : UnsupportedOneBotOperations
{
}
