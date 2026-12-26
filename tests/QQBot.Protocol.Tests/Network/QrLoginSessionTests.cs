using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Protocol.Login;

namespace QQBot.Protocol.Tests.Network;

public sealed class QrLoginSessionTests
{
    [Fact]
    public async Task ConfirmedChallengeCompletesLoginExactlyOnce()
    {
        var flow = new FakeFlow(QrPollStatus.Confirmed);
        await using var session = new QrLoginSession(AccountId.Create("test"), flow, pollInterval: TimeSpan.FromMilliseconds(1));
        LoginChallenge initial = await session.BeginLoginAsync();
        Assert.Equal(LoginStage.WaitingScan, initial.Stage);
        Assert.Equal(new byte[] { 1, 2, 3 }, initial.QrCodePng);
        LoginChallenge terminal = await session.WaitForCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(LoginStage.Online, terminal.Stage);
        Assert.Equal(1, flow.CompleteCalls);
    }

    [Fact]
    public async Task ExpiredChallengeThrowsSessionExpiredAndNeverCompletesLogin()
    {
        var flow = new FakeFlow(QrPollStatus.Expired);
        await using var session = new QrLoginSession(AccountId.Create("test"), flow, pollInterval: TimeSpan.FromMilliseconds(1));
        await session.BeginLoginAsync();
        await Assert.ThrowsAsync<SessionExpiredException>(() => session.WaitForCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, flow.CompleteCalls);
        Assert.Equal(LoginStage.Expired, session.Stage);
    }

    [Fact]
    public async Task CancelledChallengeThrowsLoginFailedAndNeverCompletesLogin()
    {
        var flow = new FakeFlow(QrPollStatus.Cancelled);
        await using var session = new QrLoginSession(AccountId.Create("test"), flow, pollInterval: TimeSpan.FromMilliseconds(1));
        await session.BeginLoginAsync();
        await Assert.ThrowsAsync<LoginFailedException>(() => session.WaitForCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, flow.CompleteCalls);
        Assert.Equal(LoginStage.Failed, session.Stage);
    }

    [Fact]
    public async Task WaitingConfirmIsEmittedWithoutDuplicateTransitions()
    {
        var flow = new FakeFlow(QrPollStatus.WaitingConfirm, QrPollStatus.Confirmed);
        await using var session = new QrLoginSession(AccountId.Create("test"), flow, pollInterval: TimeSpan.FromMilliseconds(1));
        await session.BeginLoginAsync();
        await session.WaitForCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var stages = new List<LoginStage>();
        await foreach (LoginChallenge challenge in session.ObserveLoginChallengesAsync())
            stages.Add(challenge.Stage);
        Assert.Single(stages, static stage => stage == LoginStage.WaitingConfirm);
        Assert.Equal(LoginStage.Online, stages[^1]);
    }

    private sealed class FakeFlow : IQrLoginFlow
    {
        private readonly QrPollStatus[] _statuses;
        private int _index;
        public SecretValue Token { get; } = new("qr-test-token");
        public int CompleteCalls { get; private set; }
        public FakeFlow(params QrPollStatus[] statuses) => _statuses = statuses;
        public Task<byte[]> BeginAsync(CancellationToken cancellationToken) => Task.FromResult<byte[]>([1, 2, 3]);
        public Task<QrPollStatus> PollAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            QrPollStatus status = _statuses[Math.Min(_index++, _statuses.Length - 1)];
            return Task.FromResult(status);
        }
        public Task CompleteAsync(CancellationToken cancellationToken)
        {
            CompleteCalls++;
            return Task.CompletedTask;
        }
    }
}
