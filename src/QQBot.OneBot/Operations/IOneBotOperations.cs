using System.Text.Json;
using QQBot.OneBot.Messages;

namespace QQBot.OneBot.Operations;

public sealed record OneBotSendMessageParameters
{
    public required string MessageType { get; init; }
    public long? UserId { get; init; }
    public long? GroupId { get; init; }
    public required JsonElement Message { get; init; }
    public required bool AutoEscape { get; init; }
    public required IReadOnlyList<MessageSegment> Segments { get; init; }
}

/// <summary>Persisted positive Int64 ID; a superset of the standard's int32 message_id representation.</summary>
public sealed record OneBotMessageIdParameters(long MessageId);
public sealed record OneBotForwardIdParameters(string Id);
public sealed record OneBotUserIdParameters(long UserId);
public sealed record OneBotLikeParameters(long UserId, int Times);
public sealed record OneBotGroupUserParameters(long GroupId, long UserId);
public sealed record OneBotGroupKickParameters(long GroupId, long UserId, bool RejectAddRequest);
public sealed record OneBotGroupBanParameters(long GroupId, long UserId, int Duration);
public sealed record OneBotAnonymousBanParameters(long GroupId, JsonElement? Anonymous, string? AnonymousFlag, int Duration);
public sealed record OneBotGroupToggleParameters(long GroupId, bool Enable);
public sealed record OneBotGroupAdminParameters(long GroupId, long UserId, bool Enable);
public sealed record OneBotGroupCardParameters(long GroupId, long UserId, string Card);
public sealed record OneBotGroupNameParameters(long GroupId, string GroupName);
public sealed record OneBotGroupLeaveParameters(long GroupId, bool IsDismiss);
public sealed record OneBotGroupSpecialTitleParameters(long GroupId, long UserId, string SpecialTitle, int Duration);
public sealed record OneBotFriendAddRequestParameters(string Flag, bool Approve, string Remark);
public sealed record OneBotGroupAddRequestParameters(string Flag, string SubType, bool Approve, string Reason);
public sealed record OneBotUserInfoParameters(long UserId, bool NoCache);
public sealed record OneBotGroupIdParameters(long GroupId);
public sealed record OneBotGroupInfoParameters(long GroupId, bool NoCache);
public sealed record OneBotGroupMemberInfoParameters(long GroupId, long UserId, bool NoCache);
public sealed record OneBotHonorInfoParameters(long GroupId, string Type);
public sealed record OneBotDomainParameters(string Domain);
public sealed record OneBotMediaFileParameters(string File);
public sealed record OneBotRecordParameters(string File, string OutFormat);
public sealed record OneBotRestartParameters(int Delay);

/// <summary>Host boundary. Every method returns the API's data payload, never a response envelope.</summary>
public interface IOneBotOperations
{
    ValueTask<JsonElement?> SendPrivateMsgAsync(OneBotSendMessageParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SendGroupMsgAsync(OneBotSendMessageParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SendMsgAsync(OneBotSendMessageParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> DeleteMsgAsync(OneBotMessageIdParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetMsgAsync(OneBotMessageIdParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetForwardMsgAsync(OneBotForwardIdParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SendLikeAsync(OneBotLikeParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupKickAsync(OneBotGroupKickParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupBanAsync(OneBotGroupBanParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupAnonymousBanAsync(OneBotAnonymousBanParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupWholeBanAsync(OneBotGroupToggleParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupAdminAsync(OneBotGroupAdminParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupAnonymousAsync(OneBotGroupToggleParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupCardAsync(OneBotGroupCardParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupNameAsync(OneBotGroupNameParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupLeaveAsync(OneBotGroupLeaveParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupSpecialTitleAsync(OneBotGroupSpecialTitleParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetFriendAddRequestAsync(OneBotFriendAddRequestParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetGroupAddRequestAsync(OneBotGroupAddRequestParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetLoginInfoAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetStrangerInfoAsync(OneBotUserInfoParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetFriendListAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetGroupInfoAsync(OneBotGroupInfoParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetGroupListAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetGroupMemberInfoAsync(OneBotGroupMemberInfoParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetGroupMemberListAsync(OneBotGroupIdParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetGroupHonorInfoAsync(OneBotHonorInfoParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetCookiesAsync(OneBotDomainParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetCsrfTokenAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetCredentialsAsync(OneBotDomainParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetRecordAsync(OneBotRecordParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetImageAsync(OneBotMediaFileParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> CanSendImageAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> CanSendRecordAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetStatusAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> GetVersionInfoAsync(CancellationToken cancellationToken);
    ValueTask<JsonElement?> SetRestartAsync(OneBotRestartParameters parameters, CancellationToken cancellationToken);
    ValueTask<JsonElement?> CleanCacheAsync(CancellationToken cancellationToken);
}

/// <summary>Safe default: unsupported Host capabilities fail explicitly with retcode 1400.</summary>
public abstract class UnsupportedOneBotOperations : IOneBotOperations
{
    protected static ValueTask<JsonElement?> Unsupported(CancellationToken cancellationToken, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw OneBotOperationException.Unsupported($"The Host has not implemented '{operation}'.");
    }

    public virtual ValueTask<JsonElement?> SendPrivateMsgAsync(OneBotSendMessageParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SendGroupMsgAsync(OneBotSendMessageParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SendMsgAsync(OneBotSendMessageParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> DeleteMsgAsync(OneBotMessageIdParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetMsgAsync(OneBotMessageIdParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetForwardMsgAsync(OneBotForwardIdParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SendLikeAsync(OneBotLikeParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupKickAsync(OneBotGroupKickParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupBanAsync(OneBotGroupBanParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupAnonymousBanAsync(OneBotAnonymousBanParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupWholeBanAsync(OneBotGroupToggleParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupAdminAsync(OneBotGroupAdminParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupAnonymousAsync(OneBotGroupToggleParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupCardAsync(OneBotGroupCardParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupNameAsync(OneBotGroupNameParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupLeaveAsync(OneBotGroupLeaveParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupSpecialTitleAsync(OneBotGroupSpecialTitleParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetFriendAddRequestAsync(OneBotFriendAddRequestParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetGroupAddRequestAsync(OneBotGroupAddRequestParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetLoginInfoAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetStrangerInfoAsync(OneBotUserInfoParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetFriendListAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetGroupInfoAsync(OneBotGroupInfoParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetGroupListAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetGroupMemberInfoAsync(OneBotGroupMemberInfoParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetGroupMemberListAsync(OneBotGroupIdParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetGroupHonorInfoAsync(OneBotHonorInfoParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetCookiesAsync(OneBotDomainParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetCsrfTokenAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetCredentialsAsync(OneBotDomainParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetRecordAsync(OneBotRecordParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetImageAsync(OneBotMediaFileParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> CanSendImageAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> CanSendRecordAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetStatusAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> GetVersionInfoAsync(CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> SetRestartAsync(OneBotRestartParameters p, CancellationToken ct) => Unsupported(ct);
    public virtual ValueTask<JsonElement?> CleanCacheAsync(CancellationToken ct) => Unsupported(ct);
}
