using System.Text.Json;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Core.Storage;
using QQBot.Host.Configuration;
using QQBot.Host.Logging;
using QQBot.Host.OneBot;
using QQBot.Host.Resources;
using QQBot.OneBot;
using Xunit;

namespace QQBot.Integration.Tests.OneBot;

/// <summary>Fake IQQProtocol integration tests; no test here connects to QQ or verifies live QQ behavior.</summary>
public sealed class OneBotAdapterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "QQBot.OneBot.AdapterTests", Guid.NewGuid().ToString("N"));
    private readonly SqliteDatabase _database;
    private readonly MessageIdStore _ids;
    private readonly SafeResourceLoader _resources = new(new ResourceConfiguration { AllowBase64 = true });

    public OneBotAdapterTests()
    {
        Directory.CreateDirectory(_directory);
        _database = new SqliteDatabase(Path.Combine(_directory, "messages.sqlite"));
        _ids = new MessageIdStore(_database);
    }

    [Fact]
    public void ConstructorRejectsAnotherAccountsProtocol()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        Assert.Throws<ArgumentException>(() => new QQBotOneBotApiHandler(protocol, AccountId.Create("account-b"), _ids, _resources));
        Assert.Throws<ArgumentException>(() => new OneBotEventProjector(protocol, AccountId.Create("account-b"), _ids, _resources));
    }

    [Fact]
    public async Task ProjectorEmitsRealAccountHeartbeatWithoutProtocolEvents()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        JsonElement heartbeat = default;
        while (true)
        {
            heartbeat = await projector.Events.ReadAsync(timeout.Token);
            if (heartbeat.TryGetProperty("meta_event_type", out var type) && type.GetString() == "heartbeat") break;
        }
        Assert.Equal("meta_event", heartbeat.GetProperty("post_type").GetString());
        Assert.Equal(10001, heartbeat.GetProperty("self_id").GetInt64());
        Assert.True(heartbeat.GetProperty("status").GetProperty("online").GetBoolean());
        Assert.Equal(5000, heartbeat.GetProperty("interval").GetInt64());
    }

    [Fact]
    public async Task SendPreservesSegmentOrderAndPersistentIdSupportsGetAndDelete()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var sent = await InvokeAsync(handler, "send_private_msg", """{"user_id":20002,"message":[{"type":"text","data":{"text":"hello "}},{"type":"face","data":{"id":"66"}},{"type":"at","data":{"qq":"30003"}},{"type":"text","data":{"text":"!"}}]}""");
        Assert.Equal(0, sent.Retcode);
        var id = sent.Data!.Value.GetProperty("message_id").GetInt64();
        var core = Assert.Single(protocol.Sent);
        Assert.Equal(ChatId.Private("20002"), core.Chat);
        Assert.Equal(new[] { MessageSegmentKind.Text, MessageSegmentKind.Face, MessageSegmentKind.At, MessageSegmentKind.Text }, core.Segments.Select(segment => segment.Kind));
        Assert.Equal("hello ", Assert.IsType<TextSegment>(core.Segments[0]).Text);
        Assert.Equal("30003", Assert.IsType<AtSegment>(core.Segments[2]).TargetId);

        var record = await _ids.TryResolveAsync(id, protocol.AccountId.Value);
        Assert.NotNull(record);
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", record.Key.ProtocolSequence, record.Key.ProtocolRandom, record.Key.ProtocolTimestamp);
        protocol.Messages[key] = new ChatMessage(protocol.AccountId, core.Chat, "20002", DateTimeOffset.FromUnixTimeSeconds(1_700_000_001))
        {
            SenderName = "Peer",
            ProtocolKey = key,
            Segments = [.. core.Segments]
        };
        var got = await InvokeAsync(handler, "get_msg", $"{{\"message_id\":{id}}}");
        Assert.Equal(0, got.Retcode);
        Assert.Equal(id, got.Data!.Value.GetProperty("message_id").GetInt64());
        Assert.Equal("private", got.Data.Value.GetProperty("message_type").GetString());
        Assert.Equal(4, got.Data.Value.GetProperty("message").GetArrayLength());

        var deleted = await InvokeAsync(handler, "delete_msg", $"{{\"message_id\":{id}}}");
        Assert.Equal(0, deleted.Retcode);
        Assert.Equal(key, Assert.Single(protocol.Recalled));
    }

    [Fact]
    public async Task MessageIdsAreIsolatedBetweenAccounts()
    {
        var first = new FakeQQProtocol("account-a", "10001");
        var second = new FakeQQProtocol("account-b", "10002");
        var a = new QQBotOneBotApiHandler(first, first.AccountId, _ids, _resources);
        var b = new QQBotOneBotApiHandler(second, second.AccountId, _ids, _resources);
        var sent = await InvokeAsync(a, "send_group_msg", """{"group_id":20002,"message":"secret-a"}""");
        var id = sent.Data!.Value.GetProperty("message_id").GetInt64();
        var crossGet = await InvokeAsync(b, "get_msg", $"{{\"message_id\":{id}}}");
        var crossDelete = await InvokeAsync(b, "delete_msg", $"{{\"message_id\":{id}}}");
        Assert.Equal(OneBotRetCodes.OperationFailed, crossGet.Retcode);
        Assert.Equal(OneBotRetCodes.OperationFailed, crossDelete.Retcode);
        Assert.Empty(first.Recalled);
        Assert.Empty(second.Recalled);
    }

    [Fact]
    public async Task DirectoryAndIdentityApisProjectOnlyRealProtocolFields()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        protocol.Friends.Add(new FriendContact(protocol.AccountId, "20002", "Peer") { Remark = "friend" });
        protocol.Groups.Add(new GroupInfo(protocol.AccountId, "30003", "Group") { MemberCount = 2, MaxMemberCount = 500 });
        protocol.Members.Add(new GroupMember(protocol.AccountId, ChatId.Group("30003"), "20002", "Peer") { Card = "card", Role = GroupRole.Admin });
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var login = await InvokeAsync(handler, "get_login_info", "{}");
        Assert.Equal(10001, login.Data!.Value.GetProperty("user_id").GetInt64());
        var friends = await InvokeAsync(handler, "get_friend_list", "{}");
        var friend = Assert.Single(friends.Data!.Value.EnumerateArray());
        Assert.Equal("friend", friend.GetProperty("remark").GetString());
        var group = await InvokeAsync(handler, "get_group_info", """{"group_id":30003}""");
        Assert.Equal(2, group.Data!.Value.GetProperty("member_count").GetInt32());
        var members = await InvokeAsync(handler, "get_group_member_list", """{"group_id":30003}""");
        var member = Assert.Single(members.Data!.Value.EnumerateArray());
        Assert.Equal("admin", member.GetProperty("role").GetString());
        Assert.Equal("card", member.GetProperty("card").GetString());
        var version = await InvokeAsync(handler, "get_version_info", "{}");
        Assert.Equal("QQBot.Host", version.Data!.Value.GetProperty("app_name").GetString());
    }

    [Fact]
    public async Task ResourcePolicyViolationIsRejectedBeforeUploadOrSend()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var response = await InvokeAsync(handler, "send_private_msg", """{"user_id":20002,"message":[{"type":"image","data":{"file":"/etc/passwd"}}]}""");
        Assert.Equal(OneBotRetCodes.ResourcePolicyRejected, response.Retcode);
        Assert.Empty(protocol.Uploads);
        Assert.Empty(protocol.Sent);
    }

    [Fact]
    public async Task QuickDeleteRequiresMatchingPersistedMessageAndSelfId()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var quick = new QQBotOneBotQuickOperationHandler(protocol, protocol.AccountId, _ids, _resources);
        var sent = await InvokeAsync(handler, "send_private_msg", """{"user_id":20002,"message":"delete me"}""");
        var id = sent.Data!.Value.GetProperty("message_id").GetInt64();
        var record = await _ids.TryResolveAsync(id, protocol.AccountId.Value);
        Assert.NotNull(record);
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", record.Key.ProtocolSequence, record.Key.ProtocolRandom, record.Key.ProtocolTimestamp);
        protocol.Messages[key] = new ChatMessage(protocol.AccountId, key.ChatId, "20002", DateTimeOffset.UtcNow)
        {
            ProtocolKey = key,
            SenderName = "Peer",
            Segments = [MessageSegment.Text("delete me")]
        };
        var payload = JsonSerializer.SerializeToElement(new { self_id = 10001, post_type = "message", message_type = "private", message_id = id, user_id = 20002 });
        var operation = JsonSerializer.SerializeToElement(new { delete = true });
        await Assert.ThrowsAsync<OneBotOperationException>(() => quick.HandleAsync(
            JsonSerializer.SerializeToElement(new { self_id = 99999, post_type = "message", message_type = "private", message_id = id, user_id = 20002 }), operation, CancellationToken.None));
        Assert.Empty(protocol.Recalled);
        await quick.HandleAsync(payload, operation, CancellationToken.None);
        Assert.Equal(key, Assert.Single(protocol.Recalled));
    }

    [Fact]
    public async Task ProtocolErrorsBecomeNormativeFailuresInsteadOfMockSuccess()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        protocol.GroupManagementError = new ProtocolCapabilityException(QQBotProtocolCapability.GroupManagement);
        var unsupported = await InvokeAsync(handler, "set_group_whole_ban", """{"group_id":20002,"enable":true}""");
        Assert.Equal(OneBotRetCodes.UnsupportedApi, unsupported.Retcode);
        Assert.Null(unsupported.Data);
        Assert.Equal(1, protocol.GroupManagementCalls);

        protocol.FriendsError = new InvalidOperationException("protocol directory unavailable");
        var failed = await InvokeAsync(handler, "get_friend_list", "{}");
        Assert.Equal(OneBotRetCodes.OperationFailed, failed.Retcode);
        Assert.Null(failed.Data);

        var unknownCapability = await InvokeAsync(handler, "set_group_name", """{"group_id":20002,"group_name":"new"}""");
        Assert.Equal(OneBotRetCodes.UnsupportedApi, unknownCapability.Retcode);
    }

    [Fact]
    public async Task MediaSegmentsLoadThroughSafeResourceLoaderThenUploadInOrder()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var response = await InvokeAsync(handler, "send_group_msg", """{"group_id":20002,"message":[{"type":"text","data":{"text":"a"}},{"type":"image","data":{"file":"base64://AQID"}},{"type":"text","data":{"text":"b"}}]}""");
        Assert.Equal(0, response.Retcode);
        var upload = Assert.Single(protocol.Uploads);
        Assert.Equal("application/octet-stream", upload.ContentType);
        Assert.Equal(3, upload.Size);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(protocol.UploadBytes));
        Assert.Equal(new[] { MessageSegmentKind.Text, MessageSegmentKind.Image, MessageSegmentKind.Text }, Assert.Single(protocol.Sent).Segments.Select(segment => segment.Kind));
    }

    [Fact]
    public async Task UnknownSendOutcomeIsExplicitFailureAndNeverAutomaticallyRetried()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var provisional = new MessageReceipt(protocol.AccountId, ChatId.Private("20002"), "provisional-not-confirmed", DateTimeOffset.UtcNow);
        protocol.SendError = new ProtocolMessageSendOutcomeUnknownException(provisional);
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var response = await InvokeAsync(handler, "send_private_msg", """{"user_id":20002,"message":"once"}""");
        Assert.Equal(1502, response.Retcode);
        Assert.Equal("send outcome unknown; do not retry automatically", response.Wording);
        Assert.Null(response.Data);
        Assert.Single(protocol.Sent);
    }

    [Fact]
    public async Task AsyncActionUsesBoundedQueueAndAcceptanceIsNotActionSuccess()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var logDirectory = Path.Combine(_directory, "logs");
        using var log = new BoundedStructuredLog(new LoggingConfiguration { Directory = logDirectory });
        using var queue = new BoundedOneBotBackgroundQueue(log, capacity: 2);
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources, queue);
        var response = await InvokeAsync(handler, "send_private_msg_async", """{"user_id":20002,"message":"queued"}""");
        Assert.Equal("async", response.Status);
        Assert.Equal(1, response.Retcode);
        await queue.StopAsync();
        Assert.Equal(1, queue.CompletedCount);
        Assert.Single(protocol.Sent);
    }

    [Fact]
    public async Task RealtimeMessageProjectsRealIdentityButHistoricalAndDuplicatesDoNot()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources);
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Group, "20002", 42, 7, 1_700_000_000);
        var message = new ChatMessage(protocol.AccountId, key.ChatId, "30003", DateTimeOffset.FromUnixTimeSeconds(1_700_000_001))
        {
            SenderName = "Alice",
            ProtocolKey = key,
            Segments = [MessageSegment.Text("hi"), MessageSegment.At("10001")]
        };
        var realtime = MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow);
        Assert.True(projector.TryPublish(realtime));
        Assert.False(projector.TryPublish(realtime));
        var historical = MessageBotEvent.FromMessage(message with { DeliveryKind = DeliveryKind.Historical }, DateTimeOffset.UtcNow);
        Assert.False(projector.TryPublish(historical));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var payload = await projector.Events.ReadAsync(timeout.Token);
        Assert.Equal(10001, payload.GetProperty("self_id").GetInt64());
        Assert.Equal(1_700_000_001, payload.GetProperty("time").GetInt64());
        Assert.Equal("group", payload.GetProperty("message_type").GetString());
        Assert.Equal(20002, payload.GetProperty("group_id").GetInt64());
        Assert.Equal(30003, payload.GetProperty("user_id").GetInt64());
        Assert.Equal("Alice", payload.GetProperty("sender").GetProperty("nickname").GetString());
        Assert.Equal(2, payload.GetProperty("message").GetArrayLength());
        var stableId = payload.GetProperty("message_id").GetInt64();
        var record = await _ids.TryResolveAsync(stableId, protocol.AccountId.Value);
        Assert.NotNull(record);
        Assert.Equal(42, record.Key.ProtocolSequence);
        await AssertNoProjectedEventAsync(projector);
    }

    [Fact]
    public async Task UnknownNoticesAreNotFabricatedAndFriendRequestsUseRealFlags()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var request = new FriendRequest(protocol.AccountId, "real-request-flag", "30003", "Alice") { Message = "hello" };
        protocol.Requests.Add(request);
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources);
        var unknown = new NoticeBotEvent(protocol.AccountId, "unknown", BotNoticeKind.General, DateTimeOffset.UtcNow)
        {
            Data = JsonSerializer.SerializeToElement(new { user_id = 999 })
        };
        var known = new NoticeBotEvent(protocol.AccountId, "friend", BotNoticeKind.FriendRequest, DateTimeOffset.UtcNow)
        {
            Data = JsonSerializer.SerializeToElement(new { request_id = "real-request-flag" })
        };
        Assert.False(projector.TryPublish(unknown));
        projector.TryPublish(known);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var payload = await projector.Events.ReadAsync(timeout.Token);
        Assert.Equal("request", payload.GetProperty("post_type").GetString());
        Assert.Equal("friend", payload.GetProperty("request_type").GetString());
        Assert.Equal("real-request-flag", payload.GetProperty("flag").GetString());
        Assert.Equal(30003, payload.GetProperty("user_id").GetInt64());
        await AssertNoProjectedEventAsync(projector);

        var quick = new QQBotOneBotQuickOperationHandler(protocol, protocol.AccountId, _ids, _resources);
        await Assert.ThrowsAsync<OneBotOperationException>(() => quick.HandleAsync(payload,
            JsonSerializer.SerializeToElement(new { approve = true }), CancellationToken.None));
        Assert.Empty(protocol.Responded);
        await quick.HandleAsync(payload, JsonSerializer.SerializeToElement(new { approve = true }), CancellationToken.None);
        Assert.Same(request, Assert.Single(protocol.Responded));
    }

    [Fact]
    public async Task StateChangesDoNotPretendToBeHeartbeats()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources);
        Assert.False(projector.TryPublish(StateChangedBotEvent.FromTransition(protocol.AccountId,
            new AccountStateTransition(AccountState.Online, AccountState.Offline, 2), DateTimeOffset.UtcNow)));
    }

    [Fact]
    public async Task ProjectionFailureIsIsolatedAndReportedWithoutStoppingPump()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        Exception? reported = null;
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources, 16, 256, error => reported = error);
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", 9, 1, 1_700_000_000);
        var malformed = new ChatMessage(protocol.AccountId, key.ChatId, "20002", DateTimeOffset.UtcNow)
        {
            ProtocolKey = key,
            Segments = [MessageSegment.Image(MediaReference.Empty)]
        };
        projector.TryPublish(MessageBotEvent.FromMessage(malformed, DateTimeOffset.UtcNow, "bad"));
        var validKey = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", 10, 1, 1_700_000_000);
        var valid = new ChatMessage(protocol.AccountId, validKey.ChatId, "30003", malformed.SentAt)
        {
            ProtocolKey = validKey,
            Segments = [MessageSegment.Text("ok")]
        };
        projector.TryPublish(MessageBotEvent.FromMessage(valid, DateTimeOffset.UtcNow, "good"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var payload = await projector.Events.ReadAsync(timeout.Token);
        Assert.Equal("ok", payload.GetProperty("raw_message").GetString());
        Assert.NotNull(reported);
        Assert.True(projector.ProjectionErrors >= 1);
    }

    [Fact]
    public async Task TransientProjectionFailureRetriesWithinBoundThenSucceedsOnce()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var calls = 0;
        protocol.AccountHook = _ =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new IOException("temporary storage failure");
            return Task.CompletedTask;
        };
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources);
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", 20, 1, 1_700_000_000);
        var message = new ChatMessage(protocol.AccountId, key.ChatId, "20002", DateTimeOffset.UtcNow)
        {
            ProtocolKey = key,
            Segments = [MessageSegment.Text("retry")]
        };
        projector.TryPublish(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow, "transient"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var payload = await projector.Events.ReadAsync(timeout.Token);
        Assert.Equal("retry", payload.GetProperty("raw_message").GetString());
        Assert.Equal(2, calls);
        Assert.Equal(1, projector.RetriedEvents);
        Assert.Equal(0, projector.RetryDrops);
        await AssertNoProjectedEventAsync(projector);
    }

    [Fact]
    public async Task TransientProjectionFailureStopsAfterThreeAttempts()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var calls = 0;
        protocol.AccountHook = _ =>
        {
            Interlocked.Increment(ref calls);
            throw new IOException("persistent storage failure");
        };
        var terminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = 0;
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources, 16, 256, _ =>
        {
            if (Interlocked.Increment(ref errors) == 3) terminal.SetResult();
        });
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", 21, 1, 1_700_000_000);
        var message = new ChatMessage(protocol.AccountId, key.ChatId, "20002", DateTimeOffset.UtcNow)
        {
            ProtocolKey = key,
            Segments = [MessageSegment.Text("cannot project")]
        };
        projector.TryPublish(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow, "persistent"));
        await terminal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, calls);
        Assert.Equal(2, projector.RetriedEvents);
        Assert.Equal(1, projector.RetryDrops);
        Assert.Equal(0, projector.RetryEnqueueDrops);
    }

    [Fact]
    public async Task StatusAlwaysReportsBooleanOnlineAndUnverifiedMediaCapabilityIsFalse()
    {
        var protocol = new FakeQQProtocol("account-a", "10001") { State = AccountState.Offline };
        var handler = new QQBotOneBotApiHandler(protocol, protocol.AccountId, _ids, _resources);
        var status = await InvokeAsync(handler, "get_status", "{}");
        Assert.False(status.Data!.Value.GetProperty("online").GetBoolean());
        var image = await InvokeAsync(handler, "can_send_image", "{}");
        var record = await InvokeAsync(handler, "can_send_record", "{}");
        Assert.False(image.Data!.Value.GetProperty("yes").GetBoolean());
        Assert.False(record.Data!.Value.GetProperty("yes").GetBoolean());
    }

    [Fact]
    public async Task BoundedIngressNeverWaitsForProtocolWork()
    {
        var protocol = new FakeQQProtocol("account-a", "10001");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        protocol.AccountHook = async _ => { entered.SetResult(); await release.Task; };
        await using var projector = new OneBotEventProjector(protocol, protocol.AccountId, _ids, _resources, capacity: 1);
        var key = new ProtocolMessageKey(protocol.AccountId, PeerKind.Private, "20002", 1, 1, 1_700_000_000);
        var message = new ChatMessage(protocol.AccountId, key.ChatId, "20002", DateTimeOffset.UtcNow) { ProtocolKey = key, Segments = [MessageSegment.Text("x")] };
        Assert.True(projector.TryPublish(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow, "first")));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(projector.TryPublish(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow, "second")));
        Assert.True(projector.TryPublish(MessageBotEvent.FromMessage(message, DateTimeOffset.UtcNow, "third")));
        Assert.True(projector.DroppedIngress >= 1);
        release.SetResult();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await projector.Events.ReadAsync(timeout.Token);
    }

    private static Task<OneBotResponse> InvokeAsync(QQBotOneBotApiHandler handler, string action, string parameters)
    {
        using var document = JsonDocument.Parse(parameters);
        return handler.HandleAsync(new OneBotRequest
        {
            Action = action,
            Params = document.RootElement.Clone(),
            HasEcho = false
        }, CancellationToken.None);
    }

    private static async Task AssertNoProjectedEventAsync(OneBotEventProjector projector)
    {
        using var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await projector.Events.WaitToReadAsync(quiet.Token))
            {
                var payload = await projector.Events.ReadAsync(quiet.Token);
                Assert.Equal("meta_event", payload.GetProperty("post_type").GetString());
            }
        }
        catch (OperationCanceledException) when (quiet.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        _database.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
