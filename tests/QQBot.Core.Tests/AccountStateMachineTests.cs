using QQBot.Core.State;

namespace QQBot.Core.Tests;

public class AccountStateMachineTests
{
    [Fact]
    public void LegalLifecyclePublishesOrderedTransitions()
    {
        var machine = new AccountStateMachine();
        var transitions = new List<AccountStateTransition>();
        machine.StateChanged += (_, transition) => transitions.Add(transition);
        machine.Transition(AccountState.Connecting);
        machine.Transition(AccountState.AwaitingLogin);
        machine.Transition(AccountState.Online);
        machine.Transition(AccountState.Reconnecting);
        machine.Transition(AccountState.Connecting);
        machine.Transition(AccountState.Online);
        machine.Transition(AccountState.Stopping);
        machine.Transition(AccountState.Stopped);
        Assert.Equal(8, transitions.Count);
        Assert.Equal(new[] { 1L, 2, 3, 4, 5, 6, 7, 8 }, transitions.Select(item => item.Version));
        Assert.Equal(AccountState.Online, transitions[5].Next);
    }

    [Theory]
    [InlineData(AccountState.Created, AccountState.Online)]
    [InlineData(AccountState.Created, AccountState.Reconnecting)]
    [InlineData(AccountState.AwaitingLogin, AccountState.Stopped)]
    [InlineData(AccountState.Online, AccountState.Created)]
    [InlineData(AccountState.Stopped, AccountState.Connecting)]
    [InlineData(AccountState.Faulted, AccountState.Online)]
    public void IllegalTransitionsAreRejected(AccountState initial, AccountState target)
    {
        var machine = new AccountStateMachine(initial);
        Assert.False(machine.TryTransition(target));
        Assert.Equal(initial, machine.State);
        Assert.Throws<InvalidOperationException>(() => machine.Transition(target));
    }

    [Fact]
    public void SessionExpiredRequiresManualScanAndFaultedAllowsManualRetry()
    {
        var expired = new AccountStateMachine(AccountState.Online);
        expired.Transition(AccountState.SessionExpired);
        Assert.False(expired.TryTransition(AccountState.Connecting));
        Assert.True(expired.TryTransition(AccountState.AwaitingScan));
        Assert.True(expired.TryTransition(AccountState.AwaitingConfirmation));
        Assert.True(expired.TryTransition(AccountState.LoggingIn));
        Assert.True(expired.TryTransition(AccountState.Online));

        var faulted = new AccountStateMachine(AccountState.Faulted);
        Assert.False(faulted.TryTransition(AccountState.Online));
        Assert.True(faulted.TryTransition(AccountState.Connecting));
        Assert.True(faulted.TryTransition(AccountState.Online));
    }

    [Fact]
    public void SameStateIsIdempotentAndCompareAndSwapRejectsStaleExpected()
    {
        var machine = new AccountStateMachine();
        machine.Transition(AccountState.Connecting);
        machine.Transition(AccountState.Online);
        Assert.True(machine.TryTransition(AccountState.Online));
        Assert.Equal(2, machine.Version);
        Assert.False(machine.TryTransition(AccountState.Created, AccountState.Reconnecting));
        Assert.True(machine.TryTransition(AccountState.Online, AccountState.Reconnecting));
    }

    [Fact]
    public async Task ConcurrentTransitionsPublishOnlyOneWinningChange()
    {
        var machine = new AccountStateMachine(AccountState.Connecting);
        var changes = 0;
        machine.StateChanged += (_, _) => Interlocked.Increment(ref changes);
        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => machine.TryTransition(AccountState.Online))));
        Assert.Equal(AccountState.Online, machine.State);
        Assert.Equal(1, machine.Version);
        Assert.Equal(1, changes);
    }
}
