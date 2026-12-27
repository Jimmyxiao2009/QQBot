// Generated from .upstream/onebot-11/api/public.md (OneBot 11). Do not hand-edit without updating the source audit.
#nullable enable
using System.Text.Json;

namespace QQBot.OneBot.Api;

public enum ApiParameterKind { Int64, Int32, Boolean, String, Message, Object }

public sealed record ApiParameterRule(
    string Name,
    ApiParameterKind Kind,
    bool Required = false,
    string? DefaultJson = null,
    long? Minimum = null,
    long? Maximum = null,
    int? MaximumLength = null,
    string[]? AllowedValues = null,
    string[]? Aliases = null,
    bool IsResource = false,
    bool IsMediaMessage = false,
    bool NonEmpty = false);

public sealed record ApiDefinition(
    string Action,
    string Description,
    IReadOnlyList<ApiParameterRule> Parameters,
    string ResultShape,
    bool RequiresHost = true);

/// <summary>Complete public API inventory from the vendored OneBot 11 specification.</summary>
public static class ApiCatalog
{
    public static IReadOnlyList<ApiDefinition> Definitions { get; } = new ApiDefinition[]
    {
        new("send_private_msg", "发送私聊消息", new[]
        {
            Id64("user_id"), Message(media: true), Flag("auto_escape", "false")
        }, "object(message_id:int32)"),
        new("send_group_msg", "发送群消息", new[]
        {
            Id64("group_id"), Message(media: true), Flag("auto_escape", "false")
        }, "object(message_id:int32)"),
        new("send_msg", "发送消息", new[]
        {
            Text("message_type", required: false, allowed: ["private", "group"]), Id64("user_id", required: false),
            Id64("group_id", required: false), Message(media: true), Flag("auto_escape", "false")
        }, "object(message_id:int32)"),
        new("delete_msg", "撤回消息", new[] { Id64("message_id") }, "null"),
        new("get_msg", "获取消息", new[] { Id64("message_id") }, "object(time,message_type,message_id,real_id,sender,message)"),
        new("get_forward_msg", "获取合并转发消息", new[] { Text("id", maximumLength: 1024) }, "object(message:message[])"),
        new("send_like", "发送好友赞", new[]
        {
            Id64("user_id"), new ApiParameterRule("times", ApiParameterKind.Int32, DefaultJson: "1", Minimum: 1, Maximum: 10)
        }, "null"),
        new("set_group_kick", "群组踢人", new[]
        {
            Id64("group_id"), Id64("user_id"), Flag("reject_add_request", "false")
        }, "null"),
        new("set_group_ban", "群组单人禁言", new[]
        {
            Id64("group_id"), Id64("user_id"),
            new ApiParameterRule("duration", ApiParameterKind.Int32, DefaultJson: "1800", Minimum: 0, Maximum: 2592000)
        }, "null"),
        new("set_group_anonymous_ban", "群组匿名用户禁言", new[]
        {
            Id64("group_id"), new ApiParameterRule("anonymous", ApiParameterKind.Object),
            Text("anonymous_flag", required: false, maximumLength: 4096, aliases: ["flag"]),
            new ApiParameterRule("duration", ApiParameterKind.Int32, DefaultJson: "1800", Minimum: 1, Maximum: 2592000)
        }, "null"),
        new("set_group_whole_ban", "群组全员禁言", new[] { Id64("group_id"), Flag("enable", "true") }, "null"),
        new("set_group_admin", "群组设置管理员", new[] { Id64("group_id"), Id64("user_id"), Flag("enable", "true") }, "null"),
        new("set_group_anonymous", "群组匿名", new[] { Id64("group_id"), Flag("enable", "true") }, "null"),
        new("set_group_card", "设置群名片", new[]
        {
            Id64("group_id"), Id64("user_id"), Text("card", defaultJson: "\"\"", maximumLength: 255)
        }, "null"),
        new("set_group_name", "设置群名", new[] { Id64("group_id"), Text("group_name", maximumLength: 255, nonEmpty: true) }, "null"),
        new("set_group_leave", "退出群组", new[] { Id64("group_id"), Flag("is_dismiss", "false") }, "null"),
        new("set_group_special_title", "设置群组专属头衔", new[]
        {
            Id64("group_id"), Id64("user_id"), Text("special_title", defaultJson: "\"\"", maximumLength: 255),
            new ApiParameterRule("duration", ApiParameterKind.Int32, DefaultJson: "-1", Minimum: -1, Maximum: int.MaxValue)
        }, "null"),
        new("set_friend_add_request", "处理加好友请求", new[]
        {
            Text("flag", maximumLength: 4096, nonEmpty: true), Flag("approve", "true"),
            Text("remark", defaultJson: "\"\"", maximumLength: 255)
        }, "null"),
        new("set_group_add_request", "处理加群请求／邀请", new[]
        {
            Text("flag", maximumLength: 4096, nonEmpty: true),
            Text("sub_type", allowed: ["add", "invite"], aliases: ["type"]), Flag("approve", "true"),
            Text("reason", defaultJson: "\"\"", maximumLength: 255)
        }, "null"),
        new("get_login_info", "获取登录号信息", Array.Empty<ApiParameterRule>(), "object(user_id:int64,nickname)"),
        new("get_stranger_info", "获取陌生人信息", new[] { Id64("user_id"), Flag("no_cache", "false") }, "object(user_id,nickname,sex,age)"),
        new("get_friend_list", "获取好友列表", Array.Empty<ApiParameterRule>(), "array<object(user_id,nickname,remark)>"),
        new("get_group_info", "获取群信息", new[] { Id64("group_id"), Flag("no_cache", "false") }, "object(group_id,group_name,member_count,max_member_count)"),
        new("get_group_list", "获取群列表", Array.Empty<ApiParameterRule>(), "array<get_group_info>"),
        new("get_group_member_info", "获取群成员信息", new[] { Id64("group_id"), Id64("user_id"), Flag("no_cache", "false") }, "object(group_id,user_id,nickname,card,sex,age,area,join_time,last_sent_time,level,role,unfriendly,title,title_expire_time,card_changeable)"),
        new("get_group_member_list", "获取群成员列表", new[] { Id64("group_id") }, "array<get_group_member_info>"),
        new("get_group_honor_info", "获取群荣誉信息", new[]
        {
            Id64("group_id"), Text("type", allowed: ["talkative", "performer", "legend", "strong_newbie", "emotion", "all"])
        }, "object(group_id,current_talkative?,talkative_list?,performer_list?,legend_list?,strong_newbie_list?,emotion_list?)"),
        new("get_cookies", "获取 Cookies", new[] { Text("domain", defaultJson: "\"\"", maximumLength: 253) }, "object(cookies)"),
        new("get_csrf_token", "获取 CSRF Token", Array.Empty<ApiParameterRule>(), "object(token:int32)"),
        new("get_credentials", "获取 QQ 相关接口凭证", new[] { Text("domain", defaultJson: "\"\"", maximumLength: 253) }, "object(cookies,csrf_token:int32)"),
        new("get_record", "获取语音", new[]
        {
            Resource("file"), Text("out_format", allowed: ["mp3", "amr", "wma", "m4a", "spx", "ogg", "wav", "flac"])
        }, "object(file)"),
        new("get_image", "获取图片", new[] { Resource("file") }, "object(file)"),
        new("can_send_image", "检查是否可以发送图片", Array.Empty<ApiParameterRule>(), "object(yes:boolean)"),
        new("can_send_record", "检查是否可以发送语音", Array.Empty<ApiParameterRule>(), "object(yes:boolean)"),
        new("get_status", "获取运行状态", Array.Empty<ApiParameterRule>(), "object(online:boolean|null,good:boolean)"),
        new("get_version_info", "获取版本信息", Array.Empty<ApiParameterRule>(), "object(app_name,app_version,protocol_version)"),
        new("set_restart", "重启 OneBot 实现", new[]
        {
            new ApiParameterRule("delay", ApiParameterKind.Int32, DefaultJson: "0", Minimum: 0, Maximum: int.MaxValue)
        }, "async:null"),
        new("clean_cache", "清理缓存", Array.Empty<ApiParameterRule>(), "null")
    };

    private static ApiParameterRule Id64(string name, bool required = true) =>
        new(name, ApiParameterKind.Int64, Required: required, Minimum: 1, Maximum: long.MaxValue);

    private static ApiParameterRule Flag(string name, string defaultValue) =>
        new(name, ApiParameterKind.Boolean, DefaultJson: defaultValue);

    private static ApiParameterRule Text(
        string name,
        string? defaultJson = null,
        bool required = true,
        int? maximumLength = null,
        string[]? allowed = null,
        string[]? aliases = null,
        bool nonEmpty = false) =>
        new(name, ApiParameterKind.String, Required: required && defaultJson is null, DefaultJson: defaultJson,
            MaximumLength: maximumLength, AllowedValues: allowed, Aliases: aliases, NonEmpty: nonEmpty);

    private static ApiParameterRule Resource(string name) =>
        new(name, ApiParameterKind.String, Required: true, MaximumLength: 32 * 1024 * 1024, IsResource: true);

    private static ApiParameterRule Message(bool media = false) =>
        new("message", ApiParameterKind.Message, Required: true, IsMediaMessage: media);

    public static ApiDefinition? Find(string action) => Definitions.FirstOrDefault(d => string.Equals(d.Action, action, StringComparison.Ordinal));
}
