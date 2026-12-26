using QQBot.Core.Identity;

namespace QQBot.Core.Models;

public sealed record AccountProfile(AccountId AccountId, string Uin, string Nickname)
{
    public string Signature { get; init; } = string.Empty;
    public string? AvatarUrl { get; init; }
}

public sealed record FriendContact(AccountId AccountId, string Uin, string Nickname)
{
    public string Remark { get; init; } = string.Empty;
    public string Signature { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string? AvatarUrl { get; init; }
    public string DisplayName => string.IsNullOrWhiteSpace(Remark) ? Nickname : Remark;
}

public enum GroupRole { Member, Admin, Owner }

public sealed record GroupInfo(AccountId AccountId, string GroupUin, string GroupName)
{
    public string OwnerUin { get; init; } = string.Empty;
    public int MemberCount { get; init; }
    public int MaxMemberCount { get; init; }
    public GroupRole MyRole { get; init; } = GroupRole.Member;
    public bool IsMuteAll { get; init; }
    public ChatId ChatId => ChatId.Group(GroupUin);
}

public sealed record GroupMember(AccountId AccountId, ChatId Group, string Uin, string Nickname)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Card) ? Nickname : Card;
    public string Card { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public GroupRole Role { get; init; } = GroupRole.Member;
    public DateTimeOffset? MutedUntil { get; init; }
    public bool IsMuted => MutedUntil is { } until && until > DateTimeOffset.UtcNow;
}

public enum FriendRequestState { Pending, Accepted, Rejected }

public sealed record FriendRequest(AccountId AccountId, string RequestId, string Uin, string Nickname)
{
    public string Message { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public DateTimeOffset RequestedAt { get; init; }
    public FriendRequestState State { get; init; } = FriendRequestState.Pending;
}

public sealed record UserProfile(AccountId AccountId, string Uin, string Nickname)
{
    public string Signature { get; init; } = string.Empty;
    public bool IsFriend { get; init; }
    public string? AvatarUrl { get; init; }
}
