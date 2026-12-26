using System.Runtime.CompilerServices;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.State;

namespace QQBot.Host.Tests;

/// <summary>
/// Deterministic lifecycle test double for the IQQProtocol boundary.
/// It performs no QQ/network/authentication work and is not QQ protocol validation.
/// </summary>
internal sealed class FakeQQProtocol : IQQProtocol
{
    private readonly Channel<BotEvent> _events = Channel.CreateUnbounded<BotEvent>();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeQQProtocol(AccountId accountId, Exception? startError = null)
    {
        AccountId = accountId;
        StartError = startError;
    }

    public AccountId AccountId { get; }
    public AccountState State { get; private set; } = AccountState.Created;
    public ChannelReader<BotEvent> Events => _events.Reader;
    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public Exception? StartError { get; }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StartCount++;
        _started.TrySetResult();
        if (StartError is not null) throw StartError;
        State = AccountState.Online;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StopCount++;
        State = AccountState.Stopped;
        _events.Writer.TryComplete();
        _stopped.TrySetResult();
        return Task.CompletedTask;
    }

    public Task WaitUntilStartedAsync() => _started.Task.WaitAsync(TimeSpan.FromSeconds(10));
    public Task WaitUntilStoppedAsync() => _stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    public bool TryPublish(BotEvent botEvent) => _events.Writer.TryWrite(botEvent);

    public Task<LoginChallenge> BeginLoginAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The lifecycle test double does not implement login.");

    public async IAsyncEnumerable<LoginChallenge> ObserveLoginChallengesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        yield break;
    }

    public Task<AccountProfile> GetAccountAsync(CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<IReadOnlyList<FriendContact>> GetFriendsAsync(CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<FriendContact?> GetFriendAsync(string uin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task SetFriendRemarkAsync(string uin, string remark, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task DeleteFriendAsync(string uin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<IReadOnlyList<FriendRequest>> GetFriendRequestsAsync(CancellationToken cancellationToken = default) => throw Unexpected();
    public Task RespondFriendRequestAsync(FriendRequest request, bool accept, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<UserProfile?> GetProfileAsync(string uin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<IReadOnlyList<GroupInfo>> GetGroupsAsync(CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<GroupInfo?> GetGroupAsync(string groupUin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(string groupUin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<GroupMember?> GetGroupMemberAsync(string groupUin, string memberUin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task SetMemberCardAsync(string groupUin, string memberUin, string card, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task SetMemberMuteAsync(string groupUin, string memberUin, TimeSpan duration, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task SetGroupMuteAsync(string groupUin, bool mute, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task KickMemberAsync(string groupUin, string memberUin, bool blockRejoin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task SetMemberRoleAsync(string groupUin, string memberUin, GroupRole role, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task LeaveGroupAsync(string groupUin, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<MessagePage> GetMessageHistoryAsync(ChatId chatId, string? cursor, int limit, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<ChatMessage?> GetMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<IReadOnlyList<ChatMessage>> GetForwardedMessagesAsync(string forwardId, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<Stream> DownloadMediaAsync(MediaReference media, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<MediaReference> UploadMediaAsync(ChatId chatId, MediaUploadRequest media, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task<MessageReceipt> SendMessageAsync(ChatId chatId, IReadOnlyList<MessageSegment> segments, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task RecallMessageAsync(ProtocolMessageKey key, CancellationToken cancellationToken = default) => throw Unexpected();
    public Task MarkReadAsync(ChatId chatId, string? throughMessageId = null, CancellationToken cancellationToken = default) => throw Unexpected();

    private static NotSupportedException Unexpected() =>
        new("The lifecycle test double does not implement QQ API operations.");
}
