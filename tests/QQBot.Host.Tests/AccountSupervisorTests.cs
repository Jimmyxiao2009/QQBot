using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Host.Configuration;
using QQBot.Host.Logging;
using QQBot.Host.Metrics;
using QQBot.Host.Supervision;

namespace QQBot.Host.Tests;

public sealed class AccountSupervisorTests
{
    [Fact]
    public async Task Stopping_one_account_does_not_cancel_its_sibling()
    {
        await using var logs = new TestLogScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstId = AccountId.Create("account-a");
        var secondId = AccountId.Create("account-b");
        var firstProtocol = new FakeQQProtocol(firstId);
        var secondProtocol = new FakeQQProtocol(secondId);
        var protocols = new Dictionary<string, FakeQQProtocol>
        {
            [firstId.Value] = firstProtocol,
            [secondId.Value] = secondProtocol
        };
        var metrics = new HostMetrics();
        await using var first = CreateSupervisor(firstId.Value, id => protocols[id.Value], logs.Log, metrics);
        await using var second = CreateSupervisor(secondId.Value, id => protocols[id.Value], logs.Log, metrics);

        await first.StartAsync(timeout.Token);
        await second.StartAsync(timeout.Token);
        await first.WaitUntilInitializedAsync(timeout.Token);
        await second.WaitUntilInitializedAsync(timeout.Token);
        Assert.Equal(AccountState.Online, first.State);
        Assert.Equal(AccountState.Online, second.State);

        await first.StopAsync();

        Assert.Equal(AccountState.Stopped, first.State);
        Assert.Equal(1, firstProtocol.StopCount);
        Assert.Equal(AccountState.Online, second.State);
        Assert.Equal(0, secondProtocol.StopCount);
        await second.StopAsync();
    }

    [Fact]
    public async Task Session_expired_is_terminal_and_never_automatically_reconnects()
    {
        await using var logs = new TestLogScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var id = AccountId.Create("account-a");
        var protocol = new FakeQQProtocol(id, new SessionExpiredException(id, "synthetic expiry"));
        var metrics = new HostMetrics();
        await using var supervisor = CreateSupervisor(id.Value, _ => protocol, logs.Log, metrics);

        await supervisor.StartAsync(timeout.Token);
        await protocol.WaitUntilStoppedAsync();

        Assert.Equal(AccountState.SessionExpired, supervisor.State);
        Assert.Equal(1, protocol.StartCount);
        Assert.Equal(0, supervisor.ReconnectAttempt);
        Assert.Equal(1, metrics.Snapshot().SessionExpirations);
        Assert.Equal(0, metrics.Snapshot().Reconnects);
        await Assert.ThrowsAsync<InvalidOperationException>(() => supervisor.WaitUntilInitializedAsync(timeout.Token));
    }

    [Fact]
    public async Task Stop_cancels_the_account_loop_and_stops_its_protocol()
    {
        await using var logs = new TestLogScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var id = AccountId.Create("account-a");
        var protocol = new FakeQQProtocol(id);
        await using var supervisor = CreateSupervisor(id.Value, _ => protocol, logs.Log, new HostMetrics());

        await supervisor.StartAsync(timeout.Token);
        await supervisor.WaitUntilInitializedAsync(timeout.Token);
        await supervisor.StopAsync();
        await protocol.WaitUntilStoppedAsync();

        Assert.Equal(AccountState.Stopped, supervisor.State);
        Assert.Equal(1, protocol.StartCount);
        Assert.Equal(1, protocol.StopCount);
    }

    [Fact]
    public async Task Protocol_bound_to_another_account_faults_without_starting()
    {
        await using var logs = new TestLogScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var expectedId = AccountId.Create("account-a");
        var wrongProtocol = new FakeQQProtocol(AccountId.Create("account-b"));
        await using var supervisor = CreateSupervisor(expectedId.Value, _ => wrongProtocol, logs.Log, new HostMetrics());

        await supervisor.StartAsync(timeout.Token);
        await wrongProtocol.WaitUntilStoppedAsync();

        Assert.Equal(AccountState.Faulted, supervisor.State);
        Assert.Equal(0, wrongProtocol.StartCount);
        Assert.Equal(1, wrongProtocol.StopCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => supervisor.WaitUntilInitializedAsync(timeout.Token));
    }

    private static AccountSupervisor CreateSupervisor(
        string accountId,
        Func<AccountId, IQQProtocol> factory,
        BoundedStructuredLog log,
        HostMetrics metrics) =>
        new(
            new AccountConfiguration
            {
                Id = accountId,
                AutoReconnect = true,
                Reconnect = new ReconnectConfiguration
                {
                    InitialDelayMs = 100,
                    MaxDelayMs = 100,
                    Multiplier = 1,
                    Jitter = 0
                }
            },
            factory,
            log,
            metrics,
            _ => { },
            _ => { });
}
