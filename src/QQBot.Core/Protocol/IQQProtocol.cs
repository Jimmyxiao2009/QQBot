using System.Runtime.CompilerServices;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.State;

namespace QQBot.Core.Protocol;

/// <summary>Account-lifetime QQ protocol boundary. No UI, process-global state or OneBot DTOs.</summary>
public interface IQQProtocol
{
    AccountId AccountId { get; }
    AccountState State { get; }
    ChannelReader<BotEvent> Events { get; }

    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task<LoginChallenge> BeginLoginAsync(CancellationToken cancellationToken = default);
    IAsyncEnumerable<LoginChallenge> ObserveLoginChallengesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default);

    Task<AccountProfile> GetAccountAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FriendContact>> GetFriendsAsync(CancellationToken cancellationToken = default);
    Task<FriendContact?> GetFriendAsync(string uin, CancellationToken cancellationToken = default);
    Task SetFriendRemarkAsync(string uin, string remark, CancellationToken cancellationToken = default);
    Task DeleteFriendAsync(string uin, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FriendRequest>> GetFriendRequestsAsync(CancellationToken cancellationToken = default);
    Task RespondFriendRequestAsync(FriendRequest request, bool accept, CancellationToken cancellationToken = default);
    Task<UserProfile?> GetProfileAsync(string uin, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GroupInfo>> GetGroupsAsync(CancellationToken cancellationToken = default);
    Task<GroupInfo?> GetGroupAsync(string groupUin, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(string groupUin, CancellationToken cancellationToken = default);
    Task<GroupMember?> GetGroupMemberAsync(string groupUin, string memberUin, CancellationToken cancellationToken = default);
    Task SetMemberCardAsync(string groupUin, string memberUin, string card, CancellationToken cancellationToken = default);
    Task SetMemberMuteAsync(string groupUin, string memberUin, TimeSpan duration, CancellationToken cancellationToken = default);
    Task SetGroupMuteAsync(string groupUin, bool mute, CancellationToken cancellationToken = default);
    Task KickMemberAsync(string groupUin, string memberUin, bool blockRejoin, CancellationToken cancellationToken = default);
    Task SetMemberRoleAsync(string groupUin, string memberUin, GroupRole role, CancellationToken cancellationToken = default);
    Task LeaveGroupAsync(string groupUin, CancellationToken cancellationToken = default);

    Task<MessagePage> GetMessageHistoryAsync(ChatId chatId, string? cursor, int limit, CancellationToken cancellationToken = default);
    Task<ChatMessage?> GetMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatMessage>> GetForwardedMessagesAsync(string forwardId, CancellationToken cancellationToken = default);

    Task<Stream> DownloadMediaAsync(MediaReference media, CancellationToken cancellationToken = default);
    Task<MediaReference> UploadMediaAsync(ChatId chatId, MediaUploadRequest media, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    Task<MessageReceipt> SendMessageAsync(ChatId chatId, IReadOnlyList<MessageSegment> segments, CancellationToken cancellationToken = default);
    Task RecallMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default);
    Task MarkReadAsync(ChatId chatId, string? throughMessageId = null, CancellationToken cancellationToken = default);
}
