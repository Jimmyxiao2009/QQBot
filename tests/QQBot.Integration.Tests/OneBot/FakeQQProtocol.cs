using System.Runtime.CompilerServices;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.State;

namespace QQBot.Integration.Tests.OneBot;

/// <summary>Deterministic protocol test double. These tests do not connect to QQ.</summary>
internal sealed class FakeQQProtocol : IQQProtocol
{
    private readonly Channel<BotEvent> _events = Channel.CreateUnbounded<BotEvent>();
    public AccountId AccountId { get; }
    public AccountState State { get; set; } = AccountState.Online;
    public ChannelReader<BotEvent> Events => _events.Reader;
    public AccountProfile Profile { get; set; }
    public List<FriendContact> Friends { get; } = [];
    public List<GroupInfo> Groups { get; } = [];
    public List<GroupMember> Members { get; } = [];
    public List<FriendRequest> Requests { get; } = [];
    public Dictionary<ProtocolMessageKey, ChatMessage> Messages { get; } = [];
    public List<(ChatId Chat, IReadOnlyList<MessageSegment> Segments)> Sent { get; } = [];
    public List<ProtocolMessageKey> Recalled { get; } = [];
    public List<MediaUploadRequest> Uploads { get; } = [];
    public List<byte[]> UploadBytes { get; } = [];
    public List<FriendRequest> Responded { get; } = [];
    public int GroupManagementCalls { get; private set; }
    public Exception? FriendsError { get; set; }
    public Exception? GroupManagementError { get; set; }
    public Exception? SendError { get; set; }
    public Func<CancellationToken, Task>? AccountHook { get; set; }
    private long _sequence = 100;

    public FakeQQProtocol(string accountId, string uin)
    {
        AccountId = AccountId.Create(accountId);
        Profile = new AccountProfile(AccountId, uin, $"Bot-{accountId}");
    }

    public void Emit(BotEvent botEvent) => _events.Writer.TryWrite(botEvent);
    public void Complete() => _events.Writer.TryComplete();
    public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<LoginChallenge> BeginLoginAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public async IAsyncEnumerable<LoginChallenge> ObserveLoginChallengesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public async Task<AccountProfile> GetAccountAsync(CancellationToken cancellationToken = default)
    {
        if (AccountHook is not null) await AccountHook(cancellationToken);
        return Profile;
    }

    public Task<IReadOnlyList<FriendContact>> GetFriendsAsync(CancellationToken cancellationToken = default) =>
        FriendsError is { } error ? Task.FromException<IReadOnlyList<FriendContact>>(error) : Task.FromResult<IReadOnlyList<FriendContact>>(Friends);
    public Task<FriendContact?> GetFriendAsync(string uin, CancellationToken cancellationToken = default) => Task.FromResult(Friends.FirstOrDefault(friend => friend.Uin == uin));
    public Task SetFriendRemarkAsync(string uin, string remark, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task DeleteFriendAsync(string uin, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<IReadOnlyList<FriendRequest>> GetFriendRequestsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FriendRequest>>(Requests);
    public Task RespondFriendRequestAsync(FriendRequest request, bool accept, CancellationToken cancellationToken = default)
    {
        Responded.Add(request);
        return Task.CompletedTask;
    }
    public Task<UserProfile?> GetProfileAsync(string uin, CancellationToken cancellationToken = default) => Task.FromResult<UserProfile?>(new UserProfile(AccountId, uin, $"User-{uin}"));
    public Task<IReadOnlyList<GroupInfo>> GetGroupsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GroupInfo>>(Groups);
    public Task<GroupInfo?> GetGroupAsync(string groupUin, CancellationToken cancellationToken = default) => Task.FromResult(Groups.FirstOrDefault(group => group.GroupUin == groupUin));
    public Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(string groupUin, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GroupMember>>(Members.Where(member => member.Group.PeerId == groupUin).ToArray());
    public Task<GroupMember?> GetGroupMemberAsync(string groupUin, string memberUin, CancellationToken cancellationToken = default) => Task.FromResult(Members.FirstOrDefault(member => member.Group.PeerId == groupUin && member.Uin == memberUin));
    public Task SetMemberCardAsync(string groupUin, string memberUin, string card, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SetMemberMuteAsync(string groupUin, string memberUin, TimeSpan duration, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SetGroupMuteAsync(string groupUin, bool mute, CancellationToken cancellationToken = default)
    {
        GroupManagementCalls++;
        return GroupManagementError is { } error ? Task.FromException(error) : Task.CompletedTask;
    }
    public Task KickMemberAsync(string groupUin, string memberUin, bool blockRejoin, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SetMemberRoleAsync(string groupUin, string memberUin, GroupRole role, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task LeaveGroupAsync(string groupUin, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<MessagePage> GetMessageHistoryAsync(ChatId chatId, string? cursor, int limit, CancellationToken cancellationToken = default) => Task.FromResult(new MessagePage(AccountId, chatId));
    public Task<ChatMessage?> GetMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default) => Task.FromResult(Messages.GetValueOrDefault(key));
    public Task<IReadOnlyList<ChatMessage>> GetForwardedMessagesAsync(string forwardId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
    public Task<Stream> DownloadMediaAsync(MediaReference media, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<MediaReference> UploadMediaAsync(ChatId chatId, MediaUploadRequest media, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Uploads.Add(media);
        using var buffer = new MemoryStream();
        media.Content.CopyTo(buffer);
        UploadBytes.Add(buffer.ToArray());
        return Task.FromResult(new MediaReference($"media-{Uploads.Count}", media.FileName, media.ContentType, media.Size ?? 0, null, null));
    }
    public Task<MessageReceipt> SendMessageAsync(ChatId chatId, IReadOnlyList<MessageSegment> segments, CancellationToken cancellationToken = default)
    {
        Sent.Add((chatId, segments));
        if (SendError is { } sendError) throw sendError;
        var sequence = Interlocked.Increment(ref _sequence);
        var key = new ProtocolMessageKey(AccountId, chatId.Kind, chatId.PeerId, sequence, 77, 1_700_000_000);
        return Task.FromResult(new MessageReceipt(AccountId, chatId, sequence.ToString(System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.FromUnixTimeSeconds(1_700_000_001)) { ProtocolKey = key });
    }
    public Task RecallMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default)
    {
        Recalled.Add(key);
        return Task.CompletedTask;
    }
    public Task MarkReadAsync(ChatId chatId, string? throughMessageId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
