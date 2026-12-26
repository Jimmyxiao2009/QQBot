using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using QQBot.OneBot.Api;
using Xunit;

namespace QQBot.OneBot.Tests;

public sealed class ApiValidationTests
{
    [Fact]
    public void Catalog_EnumeratesAllPublicActionsExactlyOnce()
    {
        var actions = ApiCatalog.Definitions.Select(definition => definition.Action).ToArray();

        Assert.Equal(OneBotTestData.ExpectedActions.Length, actions.Length);
        Assert.Equal(actions.Length, actions.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(OneBotTestData.ExpectedActions.OrderBy(action => action, StringComparer.Ordinal),
            actions.OrderBy(action => action, StringComparer.Ordinal));
        Assert.All(ApiCatalog.Definitions, definition =>
        {
            Assert.False(string.IsNullOrWhiteSpace(definition.Action));
            Assert.False(string.IsNullOrWhiteSpace(definition.Description));
            Assert.False(string.IsNullOrWhiteSpace(definition.ResultShape));
            Assert.Equal(definition.Action, ApiCatalog.Find(definition.Action)!.Action);
            Assert.Equal(definition.Parameters.Count,
                definition.Parameters.Select(parameter => parameter.Name).Distinct(StringComparer.Ordinal).Count());
        });
        Assert.Null(ApiCatalog.Find("SEND_PRIVATE_MSG"));
        Assert.Null(ApiCatalog.Find("not_an_action"));
    }

    [Fact]
    public void EveryCatalogAction_AcceptsItsMinimalValidParameters()
    {
        Assert.Equal(OneBotTestData.ExpectedActions.Length, OneBotTestData.MinimalParams.Count);
        foreach (var (action, parameters) in OneBotTestData.MinimalParams)
        {
            var definition = ApiCatalog.Find(action);
            Assert.NotNull(definition);
            var call = OneBotApiValidator.Validate(definition, Json(parameters));
            Assert.Equal(definition.Action, call.Definition.Action);
        }
    }

    [Fact]
    public void EveryRequiredParameter_IsRejectedWhenMissing()
    {
        foreach (var definition in ApiCatalog.Definitions)
        {
            foreach (var rule in definition.Parameters.Where(rule => rule.Required))
            {
                // send_msg infers message_type; anonymous bans accept anonymous_flag/flag instead.
                if (definition.Action == "send_msg" && rule.Name == "message_type") continue;
                if (definition.Action == "set_group_anonymous_ban" && rule.Name == "anonymous") continue;
                var parameters = JsonObject.Parse(OneBotTestData.MinimalParams[definition.Action])!.AsObject();
                parameters.Remove(rule.Name);
                // Remove any aliases too, so an alias cannot accidentally satisfy the missing-parameter check.
                if (rule.Aliases is not null)
                    foreach (var alias in rule.Aliases) parameters.Remove(alias);

                var exception = Assert.Throws<ApiValidationException>(() =>
                    OneBotApiValidator.Validate(definition, Json(parameters.ToJsonString())));
                Assert.Equal(OneBotRetCodes.InvalidRequest, exception.Retcode);
                Assert.Contains(rule.Name, exception.Message, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("send_private_msg", "{}")]
    [InlineData("send_private_msg", "{\"user_id\":1}")]
    [InlineData("send_private_msg", "{\"message\":\"hi\"}")]
    [InlineData("send_group_msg", "{\"group_id\":1}")]
    [InlineData("delete_msg", "{}")]
    [InlineData("get_msg", "{}")]
    [InlineData("get_forward_msg", "{}")]
    [InlineData("send_like", "{}")]
    [InlineData("set_group_kick", "{\"group_id\":1}")]
    [InlineData("set_group_ban", "{\"group_id\":1}")]
    [InlineData("set_group_whole_ban", "{}")]
    [InlineData("set_group_admin", "{\"group_id\":1}")]
    [InlineData("set_group_anonymous", "{}")]
    [InlineData("set_group_card", "{\"group_id\":1,\"user_id\":2}")]
    [InlineData("set_group_name", "{\"group_id\":1}")]
    [InlineData("set_group_leave", "{}")]
    [InlineData("set_group_special_title", "{\"group_id\":1,\"user_id\":2}")]
    [InlineData("set_friend_add_request", "{\"approve\":true}")]
    [InlineData("set_group_add_request", "{\"flag\":\"f\"}")]
    [InlineData("get_stranger_info", "{}")]
    [InlineData("get_group_info", "{}")]
    [InlineData("get_group_member_info", "{\"group_id\":1}")]
    [InlineData("get_group_member_list", "{}")]
    [InlineData("get_group_honor_info", "{\"group_id\":1}")]
    [InlineData("get_record", "{\"file\":\"a.mp3\"}")]
    [InlineData("get_image", "{}")]
    public void RequiredParameters_ReturnInvalidRequest(string action, string parameters) =>
        AssertInvalid(action, parameters);

    [Theory]
    [InlineData("send_private_msg", "null")]
    [InlineData("send_private_msg", "[]")]
    [InlineData("send_private_msg", "\"params\"")]
    [InlineData("send_private_msg", "1")]
    [InlineData("send_private_msg", "true")]
    public void ParamsMustBeAnObject(string action, string parameters) =>
        AssertInvalid(action, parameters);

    [Theory]
    [InlineData("send_private_msg", "{\"user_id\":1,\"message\":\"hi\",\"extra\":true}")]
    [InlineData("get_login_info", "{\"user_id\":1}")]
    [InlineData("set_group_kick", "{\"group_id\":1,\"user_id\":2,\"reject_add_request\":false,\"duration\":1}")]
    [InlineData("send_msg", "{\"group_id\":1,\"message\":\"hi\",\"channel_id\":2}")]
    public void UnknownParametersAreRejected(string action, string parameters) =>
        AssertInvalid(action, parameters);

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("1.5")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("9223372036854775808")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Int64IdsRequirePositiveIntegralNumbers(string value) =>
        AssertInvalid("send_private_msg", "{\"user_id\":" + value + ",\"message\":\"hi\"}");

    [Fact]
    public void Int64IdsAcceptLongMaxValue()
    {
        var call = Validate("send_private_msg", "{\"user_id\":9223372036854775807,\"message\":\"hi\"}");
        Assert.Equal(long.MaxValue, call.NormalizedParams.GetProperty("user_id").GetInt64());
    }

    [Theory]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("1.5")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("9223372036854775808")]
    public void MessageIdsRequirePositiveInt64Numbers(string value) =>
        AssertInvalid("get_msg", "{\"message_id\":" + value + "}");

    [Fact]
    public void MessageIdsAcceptInt64MaxValue() =>
        Assert.Equal(long.MaxValue,
            Validate("get_msg", "{\"message_id\":9223372036854775807}").NormalizedParams.GetProperty("message_id").GetInt64());

    [Fact]
    public void MessageIdsAcceptValuesAboveInt32AsCompatibilityExtension() =>
        Assert.Equal(5000000000L,
            Validate("get_msg", "{\"message_id\":5000000000}").NormalizedParams.GetProperty("message_id").GetInt64());

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void BooleanParametersRejectCoercions(string value) =>
        AssertInvalid("set_group_kick", "{\"group_id\":1,\"user_id\":2,\"reject_add_request\":" + value + "}");

    [Theory]
    [InlineData("\"123\"")]
    [InlineData("\"9223372036854775807\"")]
    public void HttpJsonIntegerStringsAreCoercedToInt64(string value)
    {
        var call = Validate("send_private_msg", "{\"user_id\":" + value + ",\"message\":\"hi\"}");
        Assert.Equal(JsonValueKind.Number, call.NormalizedParams.GetProperty("user_id").ValueKind);
        Assert.Equal(long.Parse(value.Trim('"'), System.Globalization.CultureInfo.InvariantCulture),
            call.SendMessage!.UserId);
    }

    [Theory]
    [InlineData("\"true\"", true)]
    [InlineData("\"false\"", false)]
    [InlineData("\"1\"", true)]
    [InlineData("\"0\"", false)]
    public void HttpJsonBooleanStringsAreCoerced(string value, bool expected)
    {
        var call = Validate("set_group_kick",
            "{\"group_id\":1,\"user_id\":2,\"reject_add_request\":" + value + "}");
        Assert.Equal(expected, call.NormalizedParams.GetProperty("reject_add_request").GetBoolean());
    }

    [Fact]
    public void HttpJsonAutoEscapeStringControlsMessageParsing()
    {
        var literal = Validate("send_private_msg",
            "{\"user_id\":\"123\",\"message\":\"[CQ:face,id=1]\",\"auto_escape\":\"true\"}").SendMessage!;
        Assert.Equal(123, literal.UserId);
        Assert.True(literal.AutoEscape);
        Assert.Equal("[CQ:face,id=1]", Assert.Single(literal.Segments).GetString("text"));

        var parsed = Validate("send_private_msg",
            "{\"user_id\":\"123\",\"message\":\"[CQ:face,id=1]\",\"auto_escape\":\"false\"}").SendMessage!;
        Assert.False(parsed.AutoEscape);
        Assert.Equal("face", Assert.Single(parsed.Segments).Type);
    }

    [Theory]
    [InlineData("\"01\"")]
    [InlineData("\"-0\"")]
    [InlineData("\"+1\"")]
    [InlineData("\" 1\"")]
    [InlineData("\"1 \"")]
    [InlineData("\"1.0\"")]
    [InlineData("\"1e3\"")]
    [InlineData("\"\"")]
    [InlineData("\"9223372036854775808\"")]
    public void HttpJsonIntegerStringsRejectNonCanonicalOrOverflowValues(string value) =>
        AssertInvalid("send_private_msg", "{\"user_id\":" + value + ",\"message\":\"hi\"}");

    [Theory]
    [InlineData("\"2147483648\"")]
    [InlineData("\"01\"")]
    public void HttpJsonInt32StringsRejectOverflowAndNonCanonicalValues(string value) =>
        AssertInvalid("set_restart", "{\"delay\":" + value + "}");

    [Fact]
    public void HttpJsonInt32StringsAreNormalizedForEveryInt32Rule()
    {
        Assert.Equal(2000, Validate("set_restart", "{\"delay\":\"2000\"}")
            .NormalizedParams.GetProperty("delay").GetInt32());
        Assert.Equal(1800, Validate("set_group_ban", "{\"group_id\":1,\"user_id\":2,\"duration\":\"1800\"}")
            .NormalizedParams.GetProperty("duration").GetInt32());
        Assert.Equal(10, Validate("send_like", "{\"user_id\":1,\"times\":\"10\"}")
            .NormalizedParams.GetProperty("times").GetInt32());
        Assert.Equal(-1, Validate("set_group_special_title", "{\"group_id\":1,\"user_id\":2,\"duration\":\"-1\"}")
            .NormalizedParams.GetProperty("duration").GetInt32());
    }

    [Theory]
    [InlineData("\"TRUE\"")]
    [InlineData("\"yes\"")]
    [InlineData("\" true\"")]
    [InlineData("\"2\"")]
    [InlineData("\"\"")]
    public void HttpJsonBooleanStringsRejectNonCanonicalValues(string value) =>
        AssertInvalid("set_group_kick", "{\"group_id\":1,\"user_id\":2,\"reject_add_request\":" + value + "}");

    [Fact]
    public void StringAndMessageKindsAreNotGeneralized()
    {
        var name = Validate("set_group_name", "{\"group_id\":1,\"group_name\":\"123\"}");
        Assert.Equal(JsonValueKind.String, name.NormalizedParams.GetProperty("group_name").ValueKind);
        Assert.Equal("123", name.NormalizedParams.GetProperty("group_name").GetString());

        var message = Validate("send_private_msg", "{\"user_id\":1,\"message\":\"[]\"}").SendMessage!;
        Assert.Equal(JsonValueKind.String, message.Message.ValueKind);
        Assert.Equal("[]", Assert.Single(message.Segments).GetString("text"));
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous\":\"{}\"}");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void StringParametersRejectOtherJsonTypes(string value) =>
        AssertInvalid("set_group_name", "{\"group_id\":1,\"group_name\":" + value + "}");

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("[{\"type\":\"text\",\"data\":{\"text\":1}}]")]
    [InlineData("[{\"type\":42,\"data\":{}}]")]
    public void MessageRejectsInvalidShapes(string value) =>
        AssertInvalid("send_private_msg", "{\"user_id\":1,\"message\":" + value + "}");

    [Theory]
    [InlineData("-1")]
    [InlineData("2592001")]
    [InlineData("2147483648")]
    [InlineData("1.5")]
    public void GroupBanDurationEnforcesRange(string value) =>
        AssertInvalid("set_group_ban", "{\"group_id\":1,\"user_id\":2,\"duration\":" + value + "}");

    [Theory]
    [InlineData("0", 0)]
    [InlineData("2592000", 2592000)]
    public void GroupBanDurationAcceptsInclusiveBounds(string value, int expected) =>
        Assert.Equal(expected, Validate("set_group_ban",
            "{\"group_id\":1,\"user_id\":2,\"duration\":" + value + "}").NormalizedParams.GetProperty("duration").GetInt32());

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("2147483648")]
    public void AnonymousBanDurationRejectsZeroAndOutOfRange(string value) =>
        AssertInvalid("set_group_anonymous_ban",
            "{\"group_id\":1,\"anonymous_flag\":\"f\",\"duration\":" + value + "}");

    [Theory]
    [InlineData("0")]
    [InlineData("\"0\"")]
    [InlineData("-2")]
    public void SpecialTitleDurationMustBeMinusOneOrPositive(string value) =>
        AssertInvalid("set_group_special_title",
            "{\"group_id\":1,\"user_id\":2,\"duration\":" + value + "}");

    [Theory]
    [InlineData("-1")]
    [InlineData("2147483647")]
    public void SpecialTitleDurationAcceptsPermanentAndInt32Max(string value) =>
        Assert.Equal(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
            Validate("set_group_special_title",
                "{\"group_id\":1,\"user_id\":2,\"duration\":" + value + "}").NormalizedParams.GetProperty("duration").GetInt32());

    [Theory]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public void LikeTimesEnforcesOneThroughTen(string value) =>
        AssertInvalid("send_like", "{\"user_id\":1,\"times\":" + value + "}");

    [Theory]
    [InlineData("1")]
    [InlineData("10")]
    public void LikeTimesAcceptsInclusiveBounds(string value) =>
        Assert.Equal(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
            Validate("send_like", "{\"user_id\":1,\"times\":" + value + "}").NormalizedParams.GetProperty("times").GetInt32());

    [Theory]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("1.5")]
    public void RestartDelayEnforcesNonNegativeInt32(string value) =>
        AssertInvalid("set_restart", "{\"delay\":" + value + "}");

    [Fact]
    public void DefaultsAreNormalizedForOptionalParameters()
    {
        Assert.Equal(JsonValueKind.False, Validate("send_private_msg", "{\"user_id\":1,\"message\":\"hi\"}")
            .NormalizedParams.GetProperty("auto_escape").ValueKind);
        Assert.Equal(JsonValueKind.False, Validate("get_stranger_info", "{\"user_id\":1}")
            .NormalizedParams.GetProperty("no_cache").ValueKind);
        Assert.Equal(JsonValueKind.False, Validate("get_group_info", "{\"group_id\":1}")
            .NormalizedParams.GetProperty("no_cache").ValueKind);
        Assert.Equal(JsonValueKind.False, Validate("get_group_member_info", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("no_cache").ValueKind);
        Assert.Equal(1, Validate("send_like", "{\"user_id\":1}").NormalizedParams.GetProperty("times").GetInt32());
        Assert.Equal(1800, Validate("set_group_ban", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("duration").GetInt32());
        Assert.Equal(1800, Validate("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous_flag\":\"f\"}")
            .NormalizedParams.GetProperty("duration").GetInt32());
        Assert.Equal(-1, Validate("set_group_special_title", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("duration").GetInt32());
        Assert.Equal(JsonValueKind.True, Validate("set_group_whole_ban", "{\"group_id\":1}")
            .NormalizedParams.GetProperty("enable").ValueKind);
        Assert.Equal(JsonValueKind.True, Validate("set_group_admin", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("enable").ValueKind);
        Assert.Equal(JsonValueKind.True, Validate("set_group_anonymous", "{\"group_id\":1}")
            .NormalizedParams.GetProperty("enable").ValueKind);
        Assert.Equal(JsonValueKind.False, Validate("set_group_leave", "{\"group_id\":1}")
            .NormalizedParams.GetProperty("is_dismiss").ValueKind);
        Assert.Equal(JsonValueKind.False, Validate("set_group_kick", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("reject_add_request").ValueKind);
        Assert.Equal(JsonValueKind.True, Validate("set_friend_add_request", "{\"flag\":\"f\"}")
            .NormalizedParams.GetProperty("approve").ValueKind);
        Assert.Equal(JsonValueKind.True, Validate("set_group_add_request", "{\"flag\":\"f\",\"sub_type\":\"add\"}")
            .NormalizedParams.GetProperty("approve").ValueKind);
        Assert.Equal(0, Validate("set_restart", "{}").NormalizedParams.GetProperty("delay").GetInt32());
        Assert.Equal(string.Empty, Validate("set_group_card", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("card").GetString());
        Assert.Equal(string.Empty, Validate("set_group_special_title", "{\"group_id\":1,\"user_id\":2}")
            .NormalizedParams.GetProperty("special_title").GetString());
        Assert.Equal(string.Empty, Validate("set_friend_add_request", "{\"flag\":\"f\"}")
            .NormalizedParams.GetProperty("remark").GetString());
        Assert.Equal(string.Empty, Validate("set_group_add_request", "{\"flag\":\"f\",\"sub_type\":\"add\"}")
            .NormalizedParams.GetProperty("reason").GetString());
        Assert.Equal(string.Empty, Validate("get_cookies", "{}").NormalizedParams.GetProperty("domain").GetString());
        Assert.Equal(string.Empty, Validate("get_credentials", "{}").NormalizedParams.GetProperty("domain").GetString());
    }

    [Theory]
    [InlineData("{\"user_id\":1,\"message\":\"hi\"}", "private", 1L, null)]
    [InlineData("{\"group_id\":2,\"message\":\"hi\"}", "group", null, 2L)]
    [InlineData("{\"message_type\":\"private\",\"user_id\":1,\"message\":\"hi\"}", "private", 1L, null)]
    [InlineData("{\"message_type\":\"group\",\"group_id\":2,\"message\":\"hi\"}", "group", null, 2L)]
    public void SendMsgInfersOrAcceptsExplicitDestination(string parameters, string type, long? userId, long? groupId)
    {
        var message = Validate("send_msg", parameters).SendMessage!;
        Assert.Equal(type, message.MessageType);
        Assert.Equal(userId, message.UserId);
        Assert.Equal(groupId, message.GroupId);
    }

    [Theory]
    [InlineData("{\"message\":\"hi\"}")]
    [InlineData("{\"user_id\":1,\"group_id\":2,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"private\",\"group_id\":2,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"group\",\"user_id\":1,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"private\",\"user_id\":1,\"group_id\":2,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"group\",\"group_id\":2,\"user_id\":1,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"channel\",\"user_id\":1,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":true,\"user_id\":1,\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"private\",\"message\":\"hi\"}")]
    [InlineData("{\"message_type\":\"group\",\"message\":\"hi\"}")]
    public void SendMsgRejectsMissingAmbiguousOrConflictingDestinations(string parameters) =>
        AssertInvalid("send_msg", parameters);

    [Fact]
    public void FlagAliasesAreNormalizedAndValidated()
    {
        var anonymous = Validate("set_group_anonymous_ban", "{\"group_id\":1,\"flag\":\"legacy-flag\"}");
        Assert.Equal("legacy-flag", anonymous.NormalizedParams.GetProperty("anonymous_flag").GetString());
        Assert.False(anonymous.NormalizedParams.TryGetProperty("flag", out _));

        var groupRequest = Validate("set_group_add_request", "{\"flag\":\"request-flag\",\"type\":\"invite\"}");
        Assert.Equal("invite", groupRequest.NormalizedParams.GetProperty("sub_type").GetString());
        Assert.False(groupRequest.NormalizedParams.TryGetProperty("type", out _));
        AssertInvalid("set_group_add_request", "{\"flag\":\"f\",\"type\":\"unknown\"}");
    }

    [Fact]
    public void AnonymousBanRequiresExactlyOneChoiceAndValidatesAnonymousShape()
    {
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1}");
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous_flag\":\"\"}");
        Assert.Equal(1L, Validate("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous\":{\"id\":1,\"name\":\"n\"}}")
            .NormalizedParams.GetProperty("anonymous").GetProperty("id").GetInt64());
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous\":{\"id\":\"1\"}}");
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous\":{\"name\":1}}");
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous\":{\"flag\":1}}");
        AssertInvalid("set_group_anonymous_ban", "{\"group_id\":1,\"anonymous\":[]}");
    }

    [Fact]
    public void AnonymousObjectTakesPrecedenceOverFlagAndFlagAlias()
    {
        foreach (var flagName in new[] { "anonymous_flag", "flag" })
        {
            var call = Validate("set_group_anonymous_ban",
                "{\"group_id\":1,\"anonymous\":{\"id\":7},\"" + flagName + "\":\"ignored\"}");
            Assert.Equal(7L, call.NormalizedParams.GetProperty("anonymous").GetProperty("id").GetInt64());
            Assert.False(call.NormalizedParams.TryGetProperty("anonymous_flag", out _));
            Assert.False(call.NormalizedParams.TryGetProperty("flag", out _));
        }
    }

    [Fact]
    public void StringLengthsEnumsAndDomainsAreValidated()
    {
        AssertInvalid("set_group_name", "{\"group_id\":1,\"group_name\":\"\"}");
        AssertInvalid("set_group_name", "{\"group_id\":1,\"group_name\":\"" + new string('x', 256) + "\"}");
        AssertInvalid("get_group_honor_info", "{\"group_id\":1,\"type\":\"unknown\"}");
        AssertInvalid("get_record", "{\"file\":\"a.mp3\",\"out_format\":\"unknown\"}");
        AssertInvalid("get_cookies", "{\"domain\":\"https://example.test\"}");
        AssertInvalid("get_credentials", "{\"domain\":\"example.test/path\"}");
        AssertInvalid("get_cookies", "{\"domain\":\"example.test:443\"}");
        AssertInvalid("get_cookies", "{\"domain\":\"has space.test\"}");
        Assert.Equal("example.test", Validate("get_cookies", "{\"domain\":\"example.test\"}")
            .NormalizedParams.GetProperty("domain").GetString());
    }

    [Fact]
    public void StringMessageParsesCqByDefaultAndAutoEscapePreservesLiteralText()
    {
        const string text = "before[CQ:face,id=178]after";
        var parsed = Validate("send_private_msg", "{\"user_id\":1,\"message\":\"" + text + "\"}").SendMessage!;
        Assert.False(parsed.AutoEscape);
        Assert.Collection(parsed.Segments,
            segment => Assert.Equal("before", segment.GetString("text")),
            segment => Assert.Equal("face", segment.Type),
            segment => Assert.Equal("after", segment.GetString("text")));
        Assert.Equal(text, parsed.Message.GetString());

        var literal = Validate("send_private_msg",
            "{\"user_id\":1,\"message\":\"" + text + "\",\"auto_escape\":true}").SendMessage!;
        Assert.True(literal.AutoEscape);
        var segment = Assert.Single(literal.Segments);
        Assert.Equal("text", segment.Type);
        Assert.Equal(text, segment.GetString("text"));

        const string malformed = "[CQ:face";
        AssertInvalid("send_private_msg", "{\"user_id\":1,\"message\":\"" + malformed + "\"}");
        Assert.Equal(malformed, Assert.Single(Validate("send_private_msg",
            "{\"user_id\":1,\"message\":\"" + malformed + "\",\"auto_escape\":true}").SendMessage!.Segments).GetString("text"));
    }

    [Fact]
    public void ArrayMessagePreservesOrderAndDoesNotApplyAutoEscapeToSegments()
    {
        var message = Validate("send_group_msg", """
            {"group_id":2,"auto_escape":true,"message":[
              {"type":"text","data":{"text":"[CQ:face,id=178]"}},
              {"type":"face","data":{"id":"178"}},
              {"type":"text","data":{"text":"tail"}}
            ]}
            """).SendMessage!;
        Assert.True(message.AutoEscape);
        Assert.Collection(message.Segments,
            segment => Assert.Equal("[CQ:face,id=178]", segment.GetString("text")),
            segment => Assert.Equal("face", segment.Type),
            segment => Assert.Equal("tail", segment.GetString("text")));
    }

    [Theory]
    [InlineData("https://8.8.8.8/image.png")]
    [InlineData("https://[2606:4700:4700::1111]/image.png")]
    [InlineData("https://cdn.example.test/image.png?size=large")]
    [InlineData("base64://aGVsbG8=")]
    [InlineData("BASE64://aGVsbG8=")]
    [InlineData("received-file.png")]
    public void ResourcePolicyAcceptsPublicHttpsBase64AndReceivedFileNames(string value) =>
        OneBotResourcePolicy.ValidateFileReference(value);

    [Theory]
    [InlineData("http://8.8.8.8/image.png")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://10.0.0.1/image.png")]
    [InlineData("https://172.16.0.1/image.png")]
    [InlineData("https://192.168.1.1/image.png")]
    [InlineData("https://127.0.0.1/image.png")]
    [InlineData("https://169.254.1.1/image.png")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://metadata.google.internal/computeMetadata/v1/")]
    [InlineData("https://localhost/image.png")]
    [InlineData("https://sub.localhost/image.png")]
    [InlineData("https://service.internal/image.png")]
    [InlineData("https://user:password@8.8.8.8/image.png")]
    [InlineData("https://8.8.8.8:8443/image.png")]
    [InlineData("https://8.8.8.8/image.png#fragment")]
    [InlineData("https://[::1]/image.png")]
    [InlineData("https://[fe80::1]/image.png")]
    [InlineData("https://[::ffff:127.0.0.1]/image.png")]
    [InlineData("/etc/passwd")]
    [InlineData("relative/path.png")]
    [InlineData("C:\\image.png")]
    [InlineData("..")]
    public void ResourcePolicyRejectsUnsafeReferences(string value)
    {
        var exception = Assert.Throws<ApiValidationException>(() => OneBotResourcePolicy.ValidateFileReference(value));
        Assert.Equal(1501, exception.Retcode);
    }

    [Theory]
    [InlineData("base64://")]
    [InlineData("base64://not base64!")]
    [InlineData("base64://aGVsbG8")]
    [InlineData("base64://====")]
    public void InvalidBase64IsAnInvalidRequest(string value) =>
        AssertInvalid("get_image", "{\"file\":\"" + value + "\"}");

    [Fact]
    public void MediaApisValidateResourceReferencesAndReturnThem()
    {
        var image = Validate("get_image", "{\"file\":\"https://8.8.8.8/a.png\"}");
        Assert.Equal("https://8.8.8.8/a.png", image.Resources["file"].GetString());
        var record = Validate("get_record", "{\"file\":\"base64://aGVsbG8=\",\"out_format\":\"mp3\"}");
        Assert.Equal("base64://aGVsbG8=", record.Resources["file"].GetString());
        AssertInvalid("get_image", "{\"file\":\"http://8.8.8.8/a.png\"}", 1501);
    }

    [Fact]
    public void MessageMediaAndNestedNodeResourcesAreCheckedAndIndexed()
    {
        var call = Validate("send_group_msg", """
            {"group_id":2,"message":[
              {"type":"image","data":{"file":"https://8.8.8.8/a.png"}},
              {"type":"node","data":{"content":[
                {"type":"record","data":{"file":"base64://aGVsbG8="}},
                {"type":"node","data":{"content":[{"type":"video","data":{"file":"nested.mp4"}}]}}
              ]}}
            ]}
            """);
        Assert.Equal("https://8.8.8.8/a.png", call.Resources["0.file"].GetString());
        Assert.Equal("base64://aGVsbG8=", call.Resources["1.content.0.file"].GetString());
        Assert.Equal("nested.mp4", call.Resources["1.content.1.content.0.file"].GetString());

        var exception = Assert.Throws<ApiValidationException>(() => Validate("send_group_msg", """
            {"group_id":2,"message":[{"type":"node","data":{"content":[
              {"type":"image","data":{"file":"https://127.0.0.1/private.png"}}
            ]}}]}
            """));
        Assert.Equal(1501, exception.Retcode);
        AssertInvalid("send_group_msg", "{\"group_id\":2,\"message\":[{\"type\":\"image\",\"data\":{}}]}");
        AssertInvalid("send_group_msg", "{\"group_id\":2,\"message\":[{\"type\":\"video\",\"data\":{\"file\":1}}]}");
    }

    private static ValidatedApiCall Validate(string action, string parameters) =>
        OneBotApiValidator.Validate(ApiCatalog.Find(action)!, Json(parameters));

    private static void AssertInvalid(string action, string parameters, int retcode = OneBotRetCodes.InvalidRequest)
    {
        var exception = Assert.Throws<ApiValidationException>(() => Validate(action, parameters));
        Assert.Equal(retcode, exception.Retcode);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

internal static class OneBotTestData
{
    public static readonly string[] ExpectedActions =
    {
        "send_private_msg", "send_group_msg", "send_msg", "delete_msg", "get_msg", "get_forward_msg",
        "send_like", "set_group_kick", "set_group_ban", "set_group_anonymous_ban", "set_group_whole_ban",
        "set_group_admin", "set_group_anonymous", "set_group_card", "set_group_name", "set_group_leave",
        "set_group_special_title", "set_friend_add_request", "set_group_add_request", "get_login_info",
        "get_stranger_info", "get_friend_list", "get_group_info", "get_group_list", "get_group_member_info",
        "get_group_member_list", "get_group_honor_info", "get_cookies", "get_csrf_token", "get_credentials",
        "get_record", "get_image", "can_send_image", "can_send_record", "get_status", "get_version_info",
        "set_restart", "clean_cache"
    };

    public static readonly IReadOnlyDictionary<string, string> MinimalParams = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["send_private_msg"] = "{\"user_id\":1,\"message\":\"hi\"}",
        ["send_group_msg"] = "{\"group_id\":2,\"message\":\"hi\"}",
        ["send_msg"] = "{\"group_id\":2,\"message\":\"hi\"}",
        ["delete_msg"] = "{\"message_id\":1}",
        ["get_msg"] = "{\"message_id\":1}",
        ["get_forward_msg"] = "{\"id\":\"forward-id\"}",
        ["send_like"] = "{\"user_id\":1}",
        ["set_group_kick"] = "{\"group_id\":2,\"user_id\":1}",
        ["set_group_ban"] = "{\"group_id\":2,\"user_id\":1}",
        ["set_group_anonymous_ban"] = "{\"group_id\":2,\"anonymous_flag\":\"anonymous-flag\"}",
        ["set_group_whole_ban"] = "{\"group_id\":2}",
        ["set_group_admin"] = "{\"group_id\":2,\"user_id\":1}",
        ["set_group_anonymous"] = "{\"group_id\":2}",
        ["set_group_card"] = "{\"group_id\":2,\"user_id\":1}",
        ["set_group_name"] = "{\"group_id\":2,\"group_name\":\"name\"}",
        ["set_group_leave"] = "{\"group_id\":2}",
        ["set_group_special_title"] = "{\"group_id\":2,\"user_id\":1}",
        ["set_friend_add_request"] = "{\"flag\":\"friend-flag\"}",
        ["set_group_add_request"] = "{\"flag\":\"group-flag\",\"sub_type\":\"add\"}",
        ["get_login_info"] = "{}",
        ["get_stranger_info"] = "{\"user_id\":1}",
        ["get_friend_list"] = "{}",
        ["get_group_info"] = "{\"group_id\":2}",
        ["get_group_list"] = "{}",
        ["get_group_member_info"] = "{\"group_id\":2,\"user_id\":1}",
        ["get_group_member_list"] = "{\"group_id\":2}",
        ["get_group_honor_info"] = "{\"group_id\":2,\"type\":\"all\"}",
        ["get_cookies"] = "{}",
        ["get_csrf_token"] = "{}",
        ["get_credentials"] = "{}",
        ["get_record"] = "{\"file\":\"received.mp3\",\"out_format\":\"mp3\"}",
        ["get_image"] = "{\"file\":\"received.png\"}",
        ["can_send_image"] = "{}",
        ["can_send_record"] = "{}",
        ["get_status"] = "{}",
        ["get_version_info"] = "{}",
        ["set_restart"] = "{}",
        ["clean_cache"] = "{}"
    };
}
