using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using QQBot.OneBot.Events;
using Xunit;

namespace QQBot.OneBot.Tests;

public sealed class EventSerializerTests
{
    private const long SelfId = 100001;
    private const long Time = 1700000000;

    [Fact]
    public void PrivateMessage_WritesExactFieldsOrderAndTypes()
    {
        var message = PrivateMessage() with
        {
            Font = 12,
            Sender = new OneBotSender
            {
                UserId = 200002,
                Nickname = "Alice",
                Card = "ali",
                Sex = "female",
                Age = 20,
                Area = "Shanghai",
                Level = "3",
                Role = "member",
                Title = "helper"
            }
        };

        var actual = Serialize(message);

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "message"),
            ("message_type", JsonValueKind.String, "private"),
            ("sub_type", JsonValueKind.String, "friend"),
            ("message_id", JsonValueKind.Number, 42),
            ("user_id", JsonValueKind.Number, 200002L),
            ("message", JsonValueKind.String, "hello"),
            ("raw_message", JsonValueKind.String, "hello"),
            ("font", JsonValueKind.Number, 12),
            ("sender", JsonValueKind.Object, null));
        Assert.False(actual.TryGetProperty("group_id", out _));
        Assert.False(actual.TryGetProperty("anonymous", out _));
        AssertShape(actual.GetProperty("sender"),
            ("user_id", JsonValueKind.Number, 200002L),
            ("nickname", JsonValueKind.String, "Alice"),
            ("card", JsonValueKind.String, "ali"),
            ("sex", JsonValueKind.String, "female"),
            ("age", JsonValueKind.Number, 20),
            ("area", JsonValueKind.String, "Shanghai"),
            ("level", JsonValueKind.String, "3"),
            ("role", JsonValueKind.String, "member"),
            ("title", JsonValueKind.String, "helper"));
    }

    [Fact]
    public void GroupMessage_WritesGroupIdAndAnonymousObjectBeforeMessage()
    {
        var message = PrivateMessage() with
        {
            MessageType = "group",
            SubType = "anonymous",
            GroupId = 300003,
            Anonymous = new OneBotAnonymous(400004, "anonymous", "flag-1"),
            Font = 0
        };

        var actual = Serialize(message);

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "message"),
            ("message_type", JsonValueKind.String, "group"),
            ("sub_type", JsonValueKind.String, "anonymous"),
            ("message_id", JsonValueKind.Number, 42),
            ("group_id", JsonValueKind.Number, 300003L),
            ("user_id", JsonValueKind.Number, 200002L),
            ("anonymous", JsonValueKind.Object, null),
            ("message", JsonValueKind.String, "hello"),
            ("raw_message", JsonValueKind.String, "hello"),
            ("font", JsonValueKind.Number, 0));
        AssertShape(actual.GetProperty("anonymous"),
            ("id", JsonValueKind.Number, 400004L),
            ("name", JsonValueKind.String, "anonymous"),
            ("flag", JsonValueKind.String, "flag-1"));
    }

    [Fact]
    public void Message_PersistedInt64IdIsEmittedWithoutTruncation()
    {
        var actual = Serialize(PrivateMessage() with { MessageId = 5000000000L });

        Assert.Equal(5000000000L, actual.GetProperty("message_id").GetInt64());
    }

    [Theory]
    [InlineData("\"plain text\"", JsonValueKind.String)]
    [InlineData("[{\"type\":\"text\",\"data\":{\"text\":\"hello\"}}]", JsonValueKind.Array)]
    public void Message_JsonElementRepresentationSurvivesSerialization(string json, JsonValueKind kind)
    {
        JsonElement message;
        using (var source = JsonDocument.Parse(json))
        {
            message = source.RootElement.Clone();
        }

        var actual = Serialize(PrivateMessage() with { Message = message });

        Assert.Equal(kind, actual.GetProperty("message").ValueKind);
        Assert.Equal(json, actual.GetProperty("message").GetRawText());
    }

    [Fact]
    public void Message_JsonElementRemainsUsableAfterSourceDocumentIsDisposed()
    {
        var message = PrivateMessage();
        JsonElement actual;
        using (var source = JsonDocument.Parse("[{\"borrowed\":[1,true,\"value\"]}]"))
        {
            message = message with { Message = source.RootElement };
            actual = Serialize(message);
            Assert.Equal(source.RootElement.GetRawText(), actual.GetProperty("message").GetRawText());
        }

        Assert.Equal("[{\"borrowed\":[1,true,\"value\"]}]", actual.GetProperty("message").GetRawText());
    }

    [Theory]
    [InlineData("private")]
    [InlineData("group")]
    public void Message_AllQuickOperationFieldsAreWrittenInOrder(string messageType)
    {
        var message = PrivateMessage() with
        {
            MessageType = messageType,
            GroupId = messageType == "group" ? 300003 : null,
            QuickOperations = new OneBotQuickOperations
            {
                Reply = Json("[{\"type\":\"text\",\"data\":{\"text\":\"ok\"}}]"),
                AutoEscape = false,
                AtSender = false,
                Delete = false,
                Kick = false,
                Ban = false,
                BanDuration = 0,
                Approve = false,
                Remark = string.Empty,
                Reason = string.Empty
            }
        };

        var actual = Serialize(message);

        Assert.Equal(new[] { "reply", "auto_escape", "at_sender", "delete", "kick", "ban", "ban_duration", "approve", "remark", "reason" },
            actual.EnumerateObject().SkipWhile(p => p.Name != "reply").Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Array, actual.GetProperty("reply").ValueKind);
        Assert.Equal("[{\"type\":\"text\",\"data\":{\"text\":\"ok\"}}]", actual.GetProperty("reply").GetRawText());
        foreach (var name in new[] { "auto_escape", "at_sender", "delete", "kick", "ban", "approve" })
            Assert.Equal(JsonValueKind.False, actual.GetProperty(name).ValueKind);
        Assert.Equal(0, actual.GetProperty("ban_duration").GetInt64());
        Assert.Equal(string.Empty, actual.GetProperty("remark").GetString());
        Assert.Equal(string.Empty, actual.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Message_NullOrEmptyQuickOperationsOmitAllOptionalFields(bool emptyOperations)
    {
        var message = PrivateMessage() with
        {
            QuickOperations = emptyOperations ? new OneBotQuickOperations() : null
        };

        var actual = Serialize(message);

        Assert.Equal(new[] { "time", "self_id", "post_type", "message_type", "sub_type", "message_id", "user_id", "message", "raw_message" },
            actual.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.False(actual.TryGetProperty("font", out _));
        Assert.False(actual.TryGetProperty("sender", out _));
    }

    [Fact]
    public void GroupUpload_WritesFileObjectWithDocumentedTypes()
    {
        const string fileJson = "{\"id\":\"file-id\",\"name\":\"report.txt\",\"size\":1234567890123,\"busid\":7}";
        var notice = Notice("group_upload") with
        {
            GroupId = 300003,
            UserId = 200002,
            File = Json(fileJson)
        };

        var actual = Serialize(notice);

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "notice"),
            ("notice_type", JsonValueKind.String, "group_upload"),
            ("group_id", JsonValueKind.Number, 300003L),
            ("user_id", JsonValueKind.Number, 200002L),
            ("file", JsonValueKind.Object, null));
        AssertShape(actual.GetProperty("file"),
            ("id", JsonValueKind.String, "file-id"),
            ("name", JsonValueKind.String, "report.txt"),
            ("size", JsonValueKind.Number, 1234567890123L),
            ("busid", JsonValueKind.Number, 7));
    }

    [Theory]
    [InlineData("ban", 60L)]
    [InlineData("lift_ban", 0L)]
    public void GroupBan_WritesDurationAndOperator(string subType, long duration)
    {
        var actual = Serialize(Notice("group_ban") with
        {
            SubType = subType,
            GroupId = 300003,
            OperatorId = 100001,
            UserId = 200002,
            Duration = duration
        });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "notice"),
            ("notice_type", JsonValueKind.String, "group_ban"),
            ("sub_type", JsonValueKind.String, subType),
            ("group_id", JsonValueKind.Number, 300003L),
            ("operator_id", JsonValueKind.Number, SelfId),
            ("user_id", JsonValueKind.Number, 200002L),
            ("duration", JsonValueKind.Number, duration));
    }

    [Fact]
    public void FriendAdd_WritesOnlyApplicableFields()
    {
        var actual = Serialize(Notice("friend_add") with { UserId = 200002 });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "notice"),
            ("notice_type", JsonValueKind.String, "friend_add"),
            ("user_id", JsonValueKind.Number, 200002L));
        Assert.False(actual.TryGetProperty("group_id", out _));
    }

    [Fact]
    public void GroupRecall_WritesOperatorAndInt64MessageId()
    {
        var actual = Serialize(Notice("group_recall") with
        {
            GroupId = 300003,
            OperatorId = 100001,
            UserId = 200002,
            MessageId = 5000000000L
        });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "notice"),
            ("notice_type", JsonValueKind.String, "group_recall"),
            ("group_id", JsonValueKind.Number, 300003L),
            ("operator_id", JsonValueKind.Number, SelfId),
            ("user_id", JsonValueKind.Number, 200002L),
            ("message_id", JsonValueKind.Number, 5000000000L));
    }

    [Fact]
    public void FriendRecall_WritesOnlyUserIdAndMessageId()
    {
        var actual = Serialize(Notice("friend_recall") with { UserId = 200002, MessageId = 99 });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "notice"),
            ("notice_type", JsonValueKind.String, "friend_recall"),
            ("user_id", JsonValueKind.Number, 200002L),
            ("message_id", JsonValueKind.Number, 99L));
        Assert.False(actual.TryGetProperty("group_id", out _));
        Assert.False(actual.TryGetProperty("operator_id", out _));
    }

    [Theory]
    [InlineData("poke", 400004L, null)]
    [InlineData("lucky_king", 400004L, null)]
    [InlineData("honor", null, "talkative")]
    public void Notify_WritesPokeLuckyKingAndHonorFields(string subType, long? targetId, string? honorType)
    {
        var notice = Notice("notify") with { SubType = subType, GroupId = 300003, UserId = 200002 };
        if (targetId.HasValue)
            notice = notice with { TargetId = targetId };
        if (honorType is not null)
            notice = notice with { HonorType = honorType };

        var actual = Serialize(notice);

        var expected = new List<(string Name, JsonValueKind Kind, object? Value)>
        {
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "notice"),
            ("notice_type", JsonValueKind.String, "notify"),
            ("sub_type", JsonValueKind.String, subType),
            ("group_id", JsonValueKind.Number, 300003L),
            ("user_id", JsonValueKind.Number, 200002L)
        };
        if (targetId.HasValue) expected.Add(("target_id", JsonValueKind.Number, targetId.Value));
        if (honorType is not null) expected.Add(("honor_type", JsonValueKind.String, honorType));
        AssertShape(actual, expected.ToArray());
    }

    [Fact]
    public void FriendRequest_WritesCommentFlagAndApprovalQuickOperations()
    {
        var actual = Serialize(Request("friend") with
        {
            Comment = "hello",
            Flag = "friend-flag",
            QuickOperations = new OneBotQuickOperations { Approve = true, Remark = "new friend" }
        });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "request"),
            ("request_type", JsonValueKind.String, "friend"),
            ("user_id", JsonValueKind.Number, 200002L),
            ("comment", JsonValueKind.String, "hello"),
            ("flag", JsonValueKind.String, "friend-flag"),
            ("approve", JsonValueKind.True, true),
            ("remark", JsonValueKind.String, "new friend"));
        Assert.False(actual.TryGetProperty("group_id", out _));
        Assert.False(actual.TryGetProperty("sub_type", out _));
    }

    [Fact]
    public void GroupRequest_WritesSubTypeGroupIdAndRejectionQuickOperations()
    {
        var actual = Serialize(Request("group") with
        {
            SubType = "invite",
            GroupId = 300003,
            Comment = "invite me",
            Flag = "group-flag",
            QuickOperations = new OneBotQuickOperations { Approve = false, Reason = "not available" }
        });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "request"),
            ("request_type", JsonValueKind.String, "group"),
            ("sub_type", JsonValueKind.String, "invite"),
            ("group_id", JsonValueKind.Number, 300003L),
            ("user_id", JsonValueKind.Number, 200002L),
            ("comment", JsonValueKind.String, "invite me"),
            ("flag", JsonValueKind.String, "group-flag"),
            ("approve", JsonValueKind.False, false),
            ("reason", JsonValueKind.String, "not available"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Request_NullOrEmptyQuickOperationsOmitAllOptionalFields(bool emptyOperations)
    {
        var request = Request("group") with
        {
            SubType = "add",
            GroupId = 300003,
            Comment = string.Empty,
            Flag = "flag",
            QuickOperations = emptyOperations ? new OneBotQuickOperations() : null
        };

        var actual = Serialize(request);

        Assert.Equal(new[] { "time", "self_id", "post_type", "request_type", "sub_type", "group_id", "user_id", "comment", "flag" },
            actual.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(string.Empty, actual.GetProperty("comment").GetString());
    }

    [Theory]
    [InlineData("enable")]
    [InlineData("disable")]
    [InlineData("connect")]
    public void Lifecycle_WritesOnlyLifecycleFields(string subType)
    {
        var actual = Serialize(Meta("lifecycle") with { SubType = subType });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "meta_event"),
            ("meta_event_type", JsonValueKind.String, "lifecycle"),
            ("sub_type", JsonValueKind.String, subType));
        Assert.False(actual.TryGetProperty("status", out _));
        Assert.False(actual.TryGetProperty("interval", out _));
    }

    [Fact]
    public void Heartbeat_WritesStatusOnlineGoodAndInterval()
    {
        var actual = Serialize(Meta("heartbeat") with { Online = true, Good = false, Interval = 15000 });

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "meta_event"),
            ("meta_event_type", JsonValueKind.String, "heartbeat"),
            ("status", JsonValueKind.Object, null),
            ("interval", JsonValueKind.Number, 15000L));
        AssertShape(actual.GetProperty("status"),
            ("online", JsonValueKind.True, true),
            ("good", JsonValueKind.False, false));
    }

    [Fact]
    public void Heartbeat_OptionalStatusValuesAndIntervalAreOmitted()
    {
        var actual = Serialize(Meta("heartbeat"));

        AssertShape(actual,
            ("time", JsonValueKind.Number, Time),
            ("self_id", JsonValueKind.Number, SelfId),
            ("post_type", JsonValueKind.String, "meta_event"),
            ("meta_event_type", JsonValueKind.String, "heartbeat"),
            ("status", JsonValueKind.Object, null));
        Assert.Empty(actual.GetProperty("status").EnumerateObject());
    }

    [Fact]
    public void ExtraFields_AreAppendedAfterKnownFieldsAndKeepJsonKinds()
    {
        var expectedExtra = Json("{\"nested\":[1,true,null],\"text\":\"extension\"}");
        var actual = Serialize(Notice("friend_add") with
        {
            UserId = 200002,
            ExtraFields = new Dictionary<string, JsonElement>
            {
                ["extension"] = expectedExtra,
                ["extension_flag"] = Json("false")
            }
        });

        Assert.Equal(new[] { "time", "self_id", "post_type", "notice_type", "user_id", "extension", "extension_flag" },
            actual.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(expectedExtra.GetRawText(), actual.GetProperty("extension").GetRawText());
        Assert.Equal(JsonValueKind.Object, actual.GetProperty("extension").ValueKind);
        Assert.Equal(JsonValueKind.False, actual.GetProperty("extension_flag").ValueKind);
    }

    [Theory]
    [InlineData("time")]
    [InlineData("self_id")]
    [InlineData("post_type")]
    [InlineData("message_type")]
    [InlineData("sub_type")]
    [InlineData("message_id")]
    [InlineData("user_id")]
    [InlineData("group_id")]
    [InlineData("message")]
    [InlineData("raw_message")]
    [InlineData("font")]
    [InlineData("sender")]
    [InlineData("anonymous")]
    [InlineData("notice_type")]
    [InlineData("operator_id")]
    [InlineData("duration")]
    [InlineData("target_id")]
    [InlineData("honor_type")]
    [InlineData("file")]
    [InlineData("request_type")]
    [InlineData("comment")]
    [InlineData("flag")]
    [InlineData("meta_event_type")]
    [InlineData("status")]
    [InlineData("interval")]
    [InlineData("reply")]
    [InlineData("auto_escape")]
    [InlineData("at_sender")]
    [InlineData("delete")]
    [InlineData("kick")]
    [InlineData("ban")]
    [InlineData("ban_duration")]
    [InlineData("approve")]
    [InlineData("remark")]
    [InlineData("reason")]
    public void ExtraFields_ReservedNameIsRejected(string reservedName)
    {
        var notice = Notice("friend_add") with
        {
            ExtraFields = new Dictionary<string, JsonElement> { [reservedName] = Json("null") }
        };

        var error = Assert.Throws<ArgumentException>(() => Serialize(notice));

        Assert.Contains(reservedName, error.Message, StringComparison.Ordinal);
        Assert.Equal("value", error.ParamName);
    }

    [Theory]
    [InlineData("message", "private", "friend")]
    [InlineData("message", "group", "normal")]
    [InlineData("notice", "group_ban", "ban")]
    [InlineData("request", "friend", null)]
    [InlineData("request", "group", "add")]
    [InlineData("meta_event", "lifecycle", "enable")]
    [InlineData("meta_event", "heartbeat", null)]
    public void WrongPostType_IsRejectedForEveryDto(string postType, string eventType, string? subType)
    {
        OneBotEvent value = (postType, eventType) switch
        {
            ("message", "private") => PrivateMessage(),
            ("message", "group") => PrivateMessage() with { MessageType = "group", GroupId = 300003 },
            ("notice", _) => Notice(eventType) with { SubType = subType },
            ("request", _) => Request(eventType) with { SubType = subType },
            ("meta_event", _) => Meta(eventType) with { SubType = subType },
            _ => throw new ArgumentOutOfRangeException(nameof(eventType))
        };
        value = value with { PostType = "invalid" };

        var error = Assert.Throws<ArgumentException>(() => Serialize(value));

        Assert.Contains("post_type", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("guild")]
    public void Message_InvalidMessageTypeIsRejected(string messageType)
    {
        var message = PrivateMessage() with { MessageType = messageType };

        var error = Assert.Throws<ArgumentException>(() => Serialize(message));

        Assert.Contains("message_type", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GroupMessage_MissingGroupIdIsRejected()
    {
        var message = PrivateMessage() with { MessageType = "group", GroupId = null };

        var error = Assert.Throws<ArgumentException>(() => Serialize(message));

        Assert.Contains("group_id", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{\"type\":\"node\",\"data\":{\"id\":1}}")]
    public void Message_InvalidJsonElementKindIsRejected(string messageJson)
    {
        var message = PrivateMessage() with { Message = Json(messageJson) };

        var error = Assert.Throws<ArgumentException>(() => Serialize(message));

        Assert.Contains("message", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsupportedEventShape_IsRejected()
    {
        var unsupported = new UnsupportedEvent { SelfId = SelfId, Time = Time, PostType = "custom" };

        var error = Assert.Throws<ArgumentException>(() => Serialize(unsupported));

        Assert.Contains("Unsupported OneBot event DTO", error.Message, StringComparison.Ordinal);
        Assert.Equal("value", error.ParamName);
    }

    private static OneBotMessageEvent PrivateMessage() => new()
    {
        SelfId = SelfId,
        Time = Time,
        PostType = "message",
        MessageType = "private",
        SubType = "friend",
        MessageId = 42,
        UserId = 200002,
        Message = Json("\"hello\""),
        RawMessage = "hello"
    };

    private static OneBotNoticeEvent Notice(string noticeType) => new()
    {
        SelfId = SelfId,
        Time = Time,
        PostType = "notice",
        NoticeType = noticeType
    };

    private static OneBotRequestEvent Request(string requestType) => new()
    {
        SelfId = SelfId,
        Time = Time,
        PostType = "request",
        RequestType = requestType,
        UserId = 200002,
        Flag = "flag"
    };

    private static OneBotMetaEvent Meta(string metaEventType) => new()
    {
        SelfId = SelfId,
        Time = Time,
        PostType = "meta_event",
        MetaEventType = metaEventType
    };

    private static JsonElement Serialize(OneBotEvent value) => OneBotEventSerializer.Serialize(value);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void AssertShape(JsonElement actual, params (string Name, JsonValueKind Kind, object? Value)[] expected)
    {
        Assert.Equal(expected.Select(p => p.Name), actual.EnumerateObject().Select(p => p.Name));
        foreach (var field in expected)
        {
            var property = actual.GetProperty(field.Name);
            Assert.Equal(field.Kind, property.ValueKind);
            if (field.Value is null) continue;
            switch (field.Value)
            {
                case long number:
                    Assert.Equal(number, property.GetInt64());
                    break;
                case int number:
                    Assert.Equal(number, property.GetInt32());
                    break;
                case bool boolean:
                    Assert.Equal(boolean, property.GetBoolean());
                    break;
                case string text:
                    Assert.Equal(text, property.GetString());
                    break;
                default:
                    throw new ArgumentException($"Unsupported assertion value for '{field.Name}'.", nameof(expected));
            }
        }
    }

    private sealed record UnsupportedEvent : OneBotEvent;
}
