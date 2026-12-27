using System.Globalization;
using System.Text.Json;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Core.Storage;
using QQBot.Host.Resources;
using QQBot.OneBot;
using QQBot.OneBot.Events;
using QQBot.OneBot.Operations;
using QQBot.Transport;

namespace QQBot.Host.OneBot;

/// <summary>Account-lifetime OneBot 11 adapter. It never consults a global/current account.</summary>
public sealed class QQBotOneBotApiHandler : UnsupportedOneBotOperations, IOneBotApiHandler
{
    private readonly IQQProtocol _protocol;
    private readonly AccountId _accountId;
    private readonly MessageIdStore _messageIds;
    private readonly SafeResourceLoader _resources;
    private readonly OneBotApiDispatcher _dispatcher;

    public QQBotOneBotApiHandler(IQQProtocol protocol, AccountId accountId, MessageIdStore messageIds, SafeResourceLoader resources,
        IOneBotBackgroundQueue? backgroundQueue = null)
    {
        _protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        _messageIds = messageIds ?? throw new ArgumentNullException(nameof(messageIds));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        if (protocol.AccountId != accountId)
            throw new ArgumentException("The protocol instance belongs to a different account.", nameof(protocol));
        _dispatcher = new OneBotApiDispatcher(this, backgroundQueue);
    }

    public AccountId AccountId => _accountId;

    public Task<OneBotResponse> HandleAsync(OneBotRequest request, CancellationToken cancellationToken) =>
        _dispatcher.HandleAsync(request, cancellationToken).AsTask();

    public override async ValueTask<JsonElement?> SendPrivateMsgAsync(OneBotSendMessageParameters p, CancellationToken ct) =>
        await SendAsync(p, ChatId.Private(ProtocolNumber(p.UserId, "user_id")), ct).ConfigureAwait(false);

    public override async ValueTask<JsonElement?> SendGroupMsgAsync(OneBotSendMessageParameters p, CancellationToken ct) =>
        await SendAsync(p, ChatId.Group(ProtocolNumber(p.GroupId, "group_id")), ct).ConfigureAwait(false);

    public override ValueTask<JsonElement?> SendMsgAsync(OneBotSendMessageParameters p, CancellationToken ct)
    {
        var chat = p.MessageType switch
        {
            "private" => ChatId.Private(ProtocolNumber(p.UserId, "user_id")),
            "group" => ChatId.Group(ProtocolNumber(p.GroupId, "group_id")),
            _ => throw OneBotMessageConverter.Invalid("send_msg requires message_type 'private' or 'group'.")
        };
        return new(SendAsync(p, chat, ct));
    }

    private async Task<JsonElement?> SendAsync(OneBotSendMessageParameters p, ChatId chat, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_protocol.State != AccountState.Online)
            throw Failed("The account is not online.");
        if (p.MessageType != (chat.IsGroup ? "group" : "private"))
            throw OneBotMessageConverter.Invalid("The message type does not match the destination.");
        string rawMessage;
        try { rawMessage = QQBot.OneBot.Messages.CqCodec.Serialize(p.Segments); }
        catch (QQBot.OneBot.Messages.CqCodecException exception)
        { throw new OneBotOperationException(exception.ErrorCode, exception.Message, exception); }
        var segments = await CallAsync(() => OneBotMessageConverter.ToCoreAsync(p.Segments, _accountId, _protocol, chat, _messageIds, _resources, ct), ct).ConfigureAwait(false);
        var receipt = await CallAsync(() => _protocol.SendMessageAsync(chat, segments, ct), ct).ConfigureAwait(false);
        EnsureReceipt(receipt, chat);
        if (receipt.ProtocolKey is null)
            throw Failed("The protocol send succeeded but returned no persistent protocol message key; a stable message_id cannot be issued.");
        var senderId = await LoginNumberAsync(ct).ConfigureAwait(false);
        var id = await CallAsync(() => _messageIds.GetOrCreateAsync(
            _accountId.Value, chat.IsGroup ? "group" : "private", chat.PeerId,
            receipt.ProtocolKey.Sequence, receipt.ProtocolKey.Random, receipt.ProtocolKey.UnixTimestampSeconds,
            ProtocolNumber(senderId, "self_id"),
            rawMessage, ct), ct).ConfigureAwait(false);
        if (id <= 0)
            throw Failed("The persistent message_id is outside the OneBot Int32 range.");
        return Json(id);
    }

    public override async ValueTask<JsonElement?> DeleteMsgAsync(OneBotMessageIdParameters p, CancellationToken ct)
    {
        var record = await ResolveAsync(p.MessageId, ct).ConfigureAwait(false);
        await CallAsync(() => _protocol.RecallMessageAsync(OneBotMessageConverter.ToProtocolKey(record), ct), ct).ConfigureAwait(false);
        return null;
    }

    public override async ValueTask<JsonElement?> GetMsgAsync(OneBotMessageIdParameters p, CancellationToken ct)
    {
        var record = await ResolveAsync(p.MessageId, ct).ConfigureAwait(false);
        var key = OneBotMessageConverter.ToProtocolKey(record);
        var message = await CallAsync(() => _protocol.GetMessageAsync(key, ct), ct).ConfigureAwait(false)
            ?? throw Failed("The protocol did not return the requested message.");
        EnsureMessage(message, key, record.SenderId);
        return MessageResult(message, p.MessageId);
    }

    public override async ValueTask<JsonElement?> GetForwardMsgAsync(OneBotForwardIdParameters p, CancellationToken ct)
    {
        var messages = await CallAsync(() => _protocol.GetForwardedMessagesAsync(p.Id, ct), ct).ConfigureAwait(false);
        var projected = new List<JsonElement>();
        foreach (var message in messages)
        {
            EnsureAccount(message.AccountId);
            if (message.ProtocolKey is null)
                throw Failed("A forwarded message has no persistent protocol key.");
            var id = await CallAsync(() => PersistAsync(message, ct), ct).ConfigureAwait(false);
            if (id <= 0) throw Failed("A forwarded message_id is invalid.");
            projected.Add(MessageResult(message, id));
        }
        return JsonSerializer.SerializeToElement(new { message = projected }, OneBotJson.Options);
    }

    public override ValueTask<JsonElement?> SendLikeAsync(OneBotLikeParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("IQQProtocol does not expose friend likes.");

    public override async ValueTask<JsonElement?> SetGroupKickAsync(OneBotGroupKickParameters p, CancellationToken ct)
    {
        await CallAsync(() => _protocol.KickMemberAsync(ProtocolNumber(p.GroupId, "group_id"), ProtocolNumber(p.UserId, "user_id"), p.RejectAddRequest, ct), ct).ConfigureAwait(false);
        return null;
    }

    public override async ValueTask<JsonElement?> SetGroupBanAsync(OneBotGroupBanParameters p, CancellationToken ct)
    {
        await CallAsync(() => _protocol.SetMemberMuteAsync(ProtocolNumber(p.GroupId, "group_id"), ProtocolNumber(p.UserId, "user_id"), TimeSpan.FromSeconds(p.Duration), ct), ct).ConfigureAwait(false);
        return null;
    }

    public override ValueTask<JsonElement?> SetGroupAnonymousBanAsync(OneBotAnonymousBanParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("Classic IQQProtocol cannot resolve an anonymous flag to a member.");

    public override async ValueTask<JsonElement?> SetGroupWholeBanAsync(OneBotGroupToggleParameters p, CancellationToken ct)
    {
        await CallAsync(() => _protocol.SetGroupMuteAsync(ProtocolNumber(p.GroupId, "group_id"), p.Enable, ct), ct).ConfigureAwait(false);
        return null;
    }

    public override async ValueTask<JsonElement?> SetGroupAdminAsync(OneBotGroupAdminParameters p, CancellationToken ct)
    {
        await CallAsync(() => _protocol.SetMemberRoleAsync(ProtocolNumber(p.GroupId, "group_id"), ProtocolNumber(p.UserId, "user_id"), p.Enable ? GroupRole.Admin : GroupRole.Member, ct), ct).ConfigureAwait(false);
        return null;
    }

    public override ValueTask<JsonElement?> SetGroupAnonymousAsync(OneBotGroupToggleParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("IQQProtocol does not expose group anonymous-mode configuration.");

    public override async ValueTask<JsonElement?> SetGroupCardAsync(OneBotGroupCardParameters p, CancellationToken ct)
    {
        await CallAsync(() => _protocol.SetMemberCardAsync(ProtocolNumber(p.GroupId, "group_id"), ProtocolNumber(p.UserId, "user_id"), p.Card, ct), ct).ConfigureAwait(false);
        return null;
    }

    public override ValueTask<JsonElement?> SetGroupNameAsync(OneBotGroupNameParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("IQQProtocol does not expose group renaming.");

    public override async ValueTask<JsonElement?> SetGroupLeaveAsync(OneBotGroupLeaveParameters p, CancellationToken ct)
    {
        if (p.IsDismiss)
            throw OneBotOperationException.Unsupported("IQQProtocol exposes leaving, not dissolving, a group.");
        await CallAsync(() => _protocol.LeaveGroupAsync(ProtocolNumber(p.GroupId, "group_id"), ct), ct).ConfigureAwait(false);
        return null;
    }

    public override ValueTask<JsonElement?> SetGroupSpecialTitleAsync(OneBotGroupSpecialTitleParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("IQQProtocol does not expose timed special titles.");

    public override async ValueTask<JsonElement?> SetFriendAddRequestAsync(OneBotFriendAddRequestParameters p, CancellationToken ct)
    {
        var request = await ResolveFriendRequestAsync(p.Flag, ct).ConfigureAwait(false);
        if (!p.Approve && !string.IsNullOrWhiteSpace(p.Remark))
            throw OneBotMessageConverter.Invalid("A rejected friend request cannot set a remark.");
        await CallAsync(() => _protocol.RespondFriendRequestAsync(request, p.Approve, ct), ct).ConfigureAwait(false);
        if (p.Approve && !string.IsNullOrWhiteSpace(p.Remark))
            await CallAsync(() => _protocol.SetFriendRemarkAsync(request.Uin, p.Remark, ct), ct).ConfigureAwait(false);
        return null;
    }

    public override ValueTask<JsonElement?> SetGroupAddRequestAsync(OneBotGroupAddRequestParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("Core has no group-request DTO or group-request response operation.");

    public override async ValueTask<JsonElement?> GetLoginInfoAsync(CancellationToken ct)
    {
        var profile = await CallAsync(() => _protocol.GetAccountAsync(ct), ct).ConfigureAwait(false);
        EnsureAccount(profile.AccountId);
        return JsonSerializer.SerializeToElement(new { user_id = LoginNumber(profile.Uin), nickname = profile.Nickname }, OneBotJson.Options);
    }

    public override async ValueTask<JsonElement?> GetStrangerInfoAsync(OneBotUserInfoParameters p, CancellationToken ct)
    {
        var profile = await CallAsync(() => _protocol.GetProfileAsync(ProtocolNumber(p.UserId, "user_id"), ct), ct).ConfigureAwait(false)
            ?? throw Failed("The protocol did not return the requested user profile.");
        EnsureAccount(profile.AccountId);
        return JsonSerializer.SerializeToElement(new { user_id = LoginNumber(profile.Uin), nickname = profile.Nickname }, OneBotJson.Options);
    }

    public override async ValueTask<JsonElement?> GetFriendListAsync(CancellationToken ct)
    {
        var friends = await CallAsync(() => _protocol.GetFriendsAsync(ct), ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(friends.Select(friend =>
        {
            EnsureAccount(friend.AccountId);
            return new { user_id = LoginNumber(friend.Uin), nickname = friend.Nickname, remark = friend.Remark };
        }).ToArray(), OneBotJson.Options);
    }

    public override async ValueTask<JsonElement?> GetGroupInfoAsync(OneBotGroupInfoParameters p, CancellationToken ct)
    {
        var group = await CallAsync(() => _protocol.GetGroupAsync(ProtocolNumber(p.GroupId, "group_id"), ct), ct).ConfigureAwait(false)
            ?? throw Failed("The protocol did not return the requested group.");
        EnsureAccount(group.AccountId);
        return GroupResult(group);
    }

    public override async ValueTask<JsonElement?> GetGroupListAsync(CancellationToken ct)
    {
        var groups = await CallAsync(() => _protocol.GetGroupsAsync(ct), ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(groups.Select(group =>
        {
            EnsureAccount(group.AccountId);
            return GroupResult(group);
        }).ToArray(), OneBotJson.Options);
    }

    public override async ValueTask<JsonElement?> GetGroupMemberInfoAsync(OneBotGroupMemberInfoParameters p, CancellationToken ct)
    {
        var member = await CallAsync(() => _protocol.GetGroupMemberAsync(ProtocolNumber(p.GroupId, "group_id"), ProtocolNumber(p.UserId, "user_id"), ct), ct).ConfigureAwait(false)
            ?? throw Failed("The protocol did not return the requested group member.");
        EnsureAccount(member.AccountId);
        EnsureMember(member, ChatId.Group(ProtocolNumber(p.GroupId, "group_id")));
        return MemberResult(member);
    }

    public override async ValueTask<JsonElement?> GetGroupMemberListAsync(OneBotGroupIdParameters p, CancellationToken ct)
    {
        var groupId = ProtocolNumber(p.GroupId, "group_id");
        var members = await CallAsync(() => _protocol.GetGroupMembersAsync(groupId, ct), ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(members.Select(member =>
        {
            EnsureAccount(member.AccountId);
            EnsureMember(member, ChatId.Group(groupId));
            return MemberResult(member);
        }).ToArray(), OneBotJson.Options);
    }

    public override ValueTask<JsonElement?> GetGroupHonorInfoAsync(OneBotHonorInfoParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("IQQProtocol does not expose group honors.");

    public override ValueTask<JsonElement?> GetCookiesAsync(OneBotDomainParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("QQ cookies are credentials and are never exposed by the Host adapter.");

    public override ValueTask<JsonElement?> GetCsrfTokenAsync(CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("QQ CSRF tokens are credentials and are never exposed by the Host adapter.");

    public override ValueTask<JsonElement?> GetCredentialsAsync(OneBotDomainParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("QQ credentials are never exposed by the Host adapter.");

    public override ValueTask<JsonElement?> GetRecordAsync(OneBotRecordParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("IQQProtocol has no record-format conversion operation; refusing to label other formats as converted.");

    public override async ValueTask<JsonElement?> GetImageAsync(OneBotMediaFileParameters p, CancellationToken ct)
    {
        var resource = await CallAsync(() => _resources.LoadAsync(p.File, ct), ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(new { file = $"data:{resource.ContentType};base64,{Convert.ToBase64String(resource.Bytes)}" }, OneBotJson.Options);
    }

    public override ValueTask<JsonElement?> CanSendImageAsync(CancellationToken ct) => CapabilityAsync(false, ct);
    public override ValueTask<JsonElement?> CanSendRecordAsync(CancellationToken ct) => CapabilityAsync(false, ct);

    public override ValueTask<JsonElement?> GetStatusAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var online = _protocol.State == AccountState.Online;
        return new(JsonSerializer.SerializeToElement(new { online, good = online }, OneBotJson.Options));
    }

    public override ValueTask<JsonElement?> GetVersionInfoAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new(JsonSerializer.SerializeToElement(new { app_name = "QQBot.Host", app_version = "0.1.0-alpha.1", protocol_version = "OneBot 11" }, OneBotJson.Options));
    }

    public override ValueTask<JsonElement?> SetRestartAsync(OneBotRestartParameters p, CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("The account adapter cannot restart its owning Host.");

    public override ValueTask<JsonElement?> CleanCacheAsync(CancellationToken ct) =>
        throw OneBotOperationException.Unsupported("The account adapter cannot clear Host-wide caches.");

    internal Task<long> PersistAsync(ChatMessage message, CancellationToken ct)
    {
        EnsureAccount(message.AccountId);
        if (message.ProtocolKey is not { } key)
            throw Failed("The protocol message has no persistent identity.");
        if (key.AccountId != _accountId || key.ChatId != message.ChatId)
            throw Failed("The protocol message identity does not match its account or chat.");
        return CallAsync(() => _messageIds.GetOrCreateAsync(
            _accountId.Value, message.ChatId.IsGroup ? "group" : "private", message.ChatId.PeerId,
            key.Sequence, key.Random, key.UnixTimestampSeconds, message.SenderId,
            content: null, ct), ct);
    }

    internal async Task<AccountProfile> GetAccountAsync(CancellationToken ct)
    {
        var profile = await CallAsync(() => _protocol.GetAccountAsync(ct), ct).ConfigureAwait(false);
        EnsureAccount(profile.AccountId);
        return profile;
    }

    internal Task<FriendRequest> ResolveFriendRequestAsync(string flag, CancellationToken ct) => ResolveFriendRequestCoreAsync(flag, ct);

    private async Task<FriendRequest> ResolveFriendRequestCoreAsync(string flag, CancellationToken ct)
    {
        var requests = await CallAsync(() => _protocol.GetFriendRequestsAsync(ct), ct).ConfigureAwait(false);
        var request = requests.FirstOrDefault(candidate => string.Equals(candidate.RequestId, flag, StringComparison.Ordinal));
        if (request is null)
            throw Failed("The friend-request flag is unknown or no longer pending for this account.");
        EnsureAccount(request.AccountId);
        if (request.State != FriendRequestState.Pending)
            throw Failed("The friend request is not pending.");
        return request;
    }

    private async Task<MessageIdRecord> ResolveAsync(long messageId, CancellationToken ct) =>
        messageId <= 0
            ? throw Failed("The message_id must be positive.")
            : await CallAsync(() => _messageIds.TryResolveAsync(messageId, _accountId.Value, ct), ct).ConfigureAwait(false)
        ?? throw Failed("The message_id is unknown or belongs to another account.");

    private async Task<long> LoginNumberAsync(CancellationToken ct)
    {
        var profile = await GetAccountAsync(ct).ConfigureAwait(false);
        return LoginNumber(profile.Uin);
    }

    private JsonElement MessageResult(ChatMessage message, long messageId)
    {
        var projected = OneBotMessageConverter.ToOneBot(message, messageId);
        return JsonSerializer.SerializeToElement(new
        {
            time = message.SentAt.ToUnixTimeSeconds(),
            message_type = message.ChatId.IsGroup ? "group" : "private",
            message_id = messageId,
            real_id = message.ProtocolKey?.Sequence ?? 0,
            group_id = message.ChatId.IsGroup ? long.Parse(message.ChatId.PeerId, CultureInfo.InvariantCulture) : (long?)null,
            sender = new OneBotSender { UserId = LoginNumber(message.SenderId), Nickname = message.SenderName },
            message = QQBot.OneBot.Messages.CqCodec.ToJsonElement(projected),
            raw_message = QQBot.OneBot.Messages.CqCodec.Serialize(projected)
        }, OneBotJson.Options);
    }

    private static JsonElement GroupResult(GroupInfo group) => JsonSerializer.SerializeToElement(new
    {
        group_id = LoginNumber(group.GroupUin),
        group_name = group.GroupName,
        member_count = group.MemberCount,
        max_member_count = group.MaxMemberCount
    }, OneBotJson.Options);

    private static JsonElement MemberResult(GroupMember member) => JsonSerializer.SerializeToElement(new
    {
        group_id = LoginNumber(member.Group.PeerId),
        user_id = LoginNumber(member.Uin),
        nickname = member.Nickname,
        card = member.Card,
        role = member.Role switch { GroupRole.Owner => "owner", GroupRole.Admin => "admin", _ => "member" },
        title = member.Title
    }, OneBotJson.Options);

    private void EnsureReceipt(MessageReceipt receipt, ChatId chat)
    {
        if (receipt.AccountId != _accountId || receipt.ChatId != chat)
            throw Failed("The protocol returned a receipt for another account or chat.");
        if (receipt.ProtocolKey is { } key && (key.AccountId != _accountId || key.ChatId != chat))
            throw Failed("The protocol returned a receipt with a mismatched persistent key.");
    }

    private void EnsureAccount(AccountId accountId)
    {
        if (accountId != _accountId) throw Failed("The protocol returned data for another account.");
    }

    private void EnsureMessage(ChatMessage message, ProtocolMessageKey key, string senderId)
    {
        EnsureAccount(message.AccountId);
        if (message.ProtocolKey != key || message.ChatId != key.ChatId || message.SenderId != senderId)
            throw Failed("The protocol returned a message that does not match its persistent ID.");
    }

    private static void EnsureMember(GroupMember member, ChatId group)
    {
        if (member.Group != group) throw Failed("The protocol returned a member from another group.");
    }

    private static long Number(long? value, string name) => value is > 0 ? value.Value : throw OneBotMessageConverter.Invalid($"{name} must be positive.");
    private static string Number(long value, string name) => value > 0 ? value.ToString(CultureInfo.InvariantCulture) : throw OneBotMessageConverter.Invalid($"{name} must be positive.");
    private static string ProtocolNumber(long? value, string name) => Number(Number(value, name), name);
    private static long LoginNumber(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
        ? number : throw Failed("The protocol returned a non-canonical QQ number.");

    private static ValueTask<JsonElement?> CapabilityAsync(bool available, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new(JsonSerializer.SerializeToElement(new { yes = available }, OneBotJson.Options));
    }

    private static JsonElement Json(long value) => JsonSerializer.SerializeToElement(new { message_id = value }, OneBotJson.Options);
    private static OneBotOperationException Failed(string message) => new(OneBotRetCodes.OperationFailed, message);

    private static async Task<T> CallAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return await operation().ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ProtocolCapabilityException exception) { throw OneBotOperationException.Unsupported(exception.Message, exception); }
        catch (ResourceSecurityException exception) { throw new OneBotOperationException(OneBotRetCodes.ResourcePolicyRejected, exception.Message, exception); }
        catch (MessageIdStoreDatabaseException) { throw Failed("Persistent message storage failed."); }
        catch (OneBotOperationException) { throw; }
        catch (NotSupportedException exception) { throw OneBotOperationException.Unsupported(exception.Message, exception); }
        catch (ProtocolMessageSendOutcomeUnknownException exception)
        {
            throw new OneBotOperationException(OneBotRetCodes.SendOutcomeUnknown, "send outcome unknown; do not retry automatically", exception);
        }
        catch (SessionExpiredException exception) { throw Failed(exception.Message); }
        catch (LoginFailedException) { throw Failed("The account login failed."); }
        catch (InvalidOperationException exception) { throw Failed(exception.Message); }
    }

    private static async Task CallAsync(Func<Task> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { await operation().ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ProtocolCapabilityException exception) { throw OneBotOperationException.Unsupported(exception.Message, exception); }
        catch (ResourceSecurityException exception) { throw new OneBotOperationException(OneBotRetCodes.ResourcePolicyRejected, exception.Message, exception); }
        catch (MessageIdStoreDatabaseException) { throw Failed("Persistent message storage failed."); }
        catch (OneBotOperationException) { throw; }
        catch (NotSupportedException exception) { throw OneBotOperationException.Unsupported(exception.Message, exception); }
        catch (ProtocolMessageSendOutcomeUnknownException exception)
        {
            throw new OneBotOperationException(OneBotRetCodes.SendOutcomeUnknown, "send outcome unknown; do not retry automatically", exception);
        }
        catch (SessionExpiredException) { throw Failed("The saved account session expired."); }
        catch (LoginFailedException) { throw Failed("The account login failed."); }
        catch (InvalidOperationException exception) { throw Failed(exception.Message); }
    }
}
