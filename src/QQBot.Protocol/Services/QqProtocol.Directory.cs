using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Protocol.Network;
using QQBot.Protocol.Services;

namespace QQBot.Protocol;

public sealed partial class QqProtocol
{
    public Task<IReadOnlyList<FriendContact>> GetFriendsAsync(CancellationToken cancellationToken = default)
    {
        EnsureOnline();
        return ProtocolDirectory.GetFriendsAsync(RequiredTransport(), _accountId, cancellationToken);
    }

    public async Task<FriendContact?> GetFriendAsync(string uin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Private(ValidateUin(uin, nameof(uin)));
        IReadOnlyList<FriendContact> friends = await GetFriendsAsync(cancellationToken).ConfigureAwait(false);
        return friends.FirstOrDefault(friend => friend.Uin == uin);
    }

    public Task SetFriendRemarkAsync(string uin, string remark, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Private(ValidateUin(uin, nameof(uin)));
        ArgumentNullException.ThrowIfNull(remark);
        EnsureOnline();
        return ProtocolDirectory.SetFriendRemarkAsync(RequiredTransport(), uin, remark, cancellationToken);
    }

    public Task DeleteFriendAsync(string uin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Private(ValidateUin(uin, nameof(uin)));
        EnsureOnline();
        return ProtocolDirectory.DeleteFriendAsync(RequiredTransport(), uin, cancellationToken);
    }

    public Task<IReadOnlyList<FriendRequest>> GetFriendRequestsAsync(CancellationToken cancellationToken = default)
        => throw new ProtocolCapabilityException(QQBotProtocolCapability.FriendRequests,
            "The verified upstream classic QQ implementation does not expose friend-request enumeration.");

    public Task RespondFriendRequestAsync(FriendRequest request, bool accept, CancellationToken cancellationToken = default)
        => throw new ProtocolCapabilityException(QQBotProtocolCapability.FriendRequests,
            "The verified upstream classic QQ implementation does not expose friend-request responses.");

    public Task<UserProfile?> GetProfileAsync(string uin, CancellationToken cancellationToken = default)
        => throw new ProtocolCapabilityException(QQBotProtocolCapability.AccountInfo,
            "A verified cross-platform profile query is not present in the classic QQ implementation.");

    public Task<IReadOnlyList<GroupInfo>> GetGroupsAsync(CancellationToken cancellationToken = default)
    {
        EnsureOnline();
        return ProtocolDirectory.GetGroupsAsync(RequiredTransport(), _accountId, cancellationToken);
    }

    public async Task<GroupInfo?> GetGroupAsync(string groupUin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        EnsureOnline();
        return await ProtocolDirectory.GetGroupAsync(RequiredTransport(), _accountId, groupUin, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(string groupUin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        EnsureOnline();
        return ProtocolDirectory.GetGroupMembersAsync(RequiredTransport(), _accountId, groupUin, groupUin, cancellationToken);
    }

    public async Task<GroupMember?> GetGroupMemberAsync(string groupUin, string memberUin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        _ = ChatId.Private(ValidateUin(memberUin, nameof(memberUin)));
        IReadOnlyList<GroupMember> members = await GetGroupMembersAsync(groupUin, cancellationToken).ConfigureAwait(false);
        return members.FirstOrDefault(member => member.Uin == memberUin);
    }

    public Task SetMemberCardAsync(string groupUin, string memberUin, string card, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        _ = ChatId.Private(ValidateUin(memberUin, nameof(memberUin)));
        ArgumentNullException.ThrowIfNull(card);
        EnsureOnline();
        return ProtocolDirectory.SetMemberCardAsync(RequiredTransport(), groupUin, memberUin, card, cancellationToken);
    }

    public Task SetMemberMuteAsync(string groupUin, string memberUin, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        _ = ChatId.Private(ValidateUin(memberUin, nameof(memberUin)));
        if (duration < TimeSpan.Zero || duration > TimeSpan.FromDays(30))
            throw new ArgumentOutOfRangeException(nameof(duration));
        EnsureOnline();
        return ProtocolDirectory.SetMemberMuteAsync(RequiredTransport(), groupUin, memberUin, duration, cancellationToken);
    }

    public Task SetGroupMuteAsync(string groupUin, bool mute, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        EnsureOnline();
        return ProtocolDirectory.SetGroupMuteAsync(RequiredTransport(), groupUin, mute, cancellationToken);
    }

    public Task KickMemberAsync(string groupUin, string memberUin, bool blockRejoin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        _ = ChatId.Private(ValidateUin(memberUin, nameof(memberUin)));
        EnsureOnline();
        return ProtocolDirectory.KickMemberAsync(RequiredTransport(), groupUin, memberUin, blockRejoin, cancellationToken);
    }

    public Task SetMemberRoleAsync(string groupUin, string memberUin, GroupRole role, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        _ = ChatId.Private(ValidateUin(memberUin, nameof(memberUin)));
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));
        EnsureOnline();
        return ProtocolDirectory.SetMemberRoleAsync(RequiredTransport(), groupUin, memberUin, role, cancellationToken);
    }

    public Task LeaveGroupAsync(string groupUin, CancellationToken cancellationToken = default)
    {
        _ = ChatId.Group(ValidateUin(groupUin, nameof(groupUin)));
        EnsureOnline();
        return ProtocolDirectory.LeaveGroupAsync(RequiredTransport(), groupUin, cancellationToken);
    }

    private ISsoTransport RequiredTransport() => _transport ?? throw new InvalidOperationException("QQ transport is unavailable.");

    private static string ValidateUin(string value, string parameterName)
    {
        if (!ChatId.TryCreate(PeerKind.Private, value, out _))
            throw new ArgumentException("Expected a canonical positive decimal QQ number.", parameterName);
        return value;
    }
}
