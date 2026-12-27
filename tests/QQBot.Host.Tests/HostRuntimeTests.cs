using System.Net;
using System.Net.Sockets;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Host.Configuration;
using QQBot.Host.Connections;
using QQBot.Host.Metrics;
using QQBot.Host.Storage;

namespace QQBot.Host.Tests;

public sealed class HostRuntimeTests
{
    [Fact]
    public async Task Logout_stops_account_and_deletes_classic_ticket_credential()
    {
        using var temporary = new TestTemporaryDirectory();
        await using var logs = new TestLogScope();
        var id = AccountId.Create("account-logout");
        var credentials = new NullCredentialStore();
        using var accounts = new SqliteAccountStore(System.IO.Path.Combine(temporary.Path, "data"), credentials);
        var configuration = new HostConfiguration
        {
            Accounts = [new AccountConfiguration { Id = id.Value }],
            Management = new ManagementConfiguration { Listen = "pipe:logout-test", TokenFile = System.IO.Path.Combine(temporary.Path, "token") }
        };
        await using var runtime = new HostRuntime(configuration, System.IO.Path.Combine(temporary.Path, "config.json"),
            _ => new FakeQQProtocol(id), protocolConfigured: true, logs.Log, new HostMetrics(), credentials, accounts,
            Array.Empty<IOneBotConnection>(), apiInvoker: null, nativeDiagnostics: null, eventSink: null);

        await runtime.StartAsync(CancellationToken.None);
        await runtime.LogoutAsync(id.Value);

        Assert.Contains((id.Value, "qqbot.classic.tickets.v1"), credentials.Deleted);
        Assert.Equal("Stopped", runtime.Snapshot().Accounts.Single().State);
    }

    [Fact]
    public async Task Runtime_contains_one_account_startup_failure_and_keeps_sibling_online()
    {
        using var temporary = new TestTemporaryDirectory();
        await using var logs = new TestLogScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var accounts = new SqliteAccountStore(
            System.IO.Path.Combine(temporary.Path, "data"),
            new NullCredentialStore());
        var failedId = AccountId.Create("account-a");
        var healthyId = AccountId.Create("account-b");
        var failedProtocol = new FakeQQProtocol(failedId, new SessionExpiredException(failedId, "synthetic expiry"));
        var healthyProtocol = new FakeQQProtocol(healthyId);
        var protocols = new Dictionary<string, FakeQQProtocol>
        {
            [failedId.Value] = failedProtocol,
            [healthyId.Value] = healthyProtocol
        };
        var configuration = new HostConfiguration
        {
            Accounts =
            [
                new AccountConfiguration { Id = failedId.Value },
                new AccountConfiguration { Id = healthyId.Value }
            ],
            Management = new ManagementConfiguration
            {
                Listen = $"tcp:127.0.0.1:{FreeLoopbackPort()}",
                TokenFile = System.IO.Path.Combine(temporary.Path, "management.token")
            }
        };

        await using var runtime = new HostRuntime(
            configuration,
            System.IO.Path.Combine(temporary.Path, "config.json"),
            id => protocols[id.Value],
            protocolConfigured: true,
            logs.Log,
            new HostMetrics(),
            new NullCredentialStore(),
            accounts,
            Array.Empty<IOneBotConnection>(),
            apiInvoker: null,
            nativeDiagnostics: null,
            eventSink: null);

        await runtime.StartAsync(timeout.Token);
        var snapshot = runtime.Snapshot();
        var summaries = snapshot.Accounts.ToDictionary(x => x.Id);

        Assert.True(snapshot.ManagementRunning);
        Assert.True(snapshot.ProtocolConfigured);
        Assert.Equal("SessionExpired", summaries[failedId.Value].State);
        Assert.Equal("Online", summaries[healthyId.Value].State);
        Assert.Equal(1, failedProtocol.StartCount);
        Assert.Equal(1, healthyProtocol.StartCount);
    }

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class NullCredentialStore : ISecureCredentialStore
    {
        public List<(string Account, string Name)> Deleted { get; } = [];
        public string Mode => "test";
        public Task SetAsync(string accountId, string name, byte[] value, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<byte[]?> GetAsync(string accountId, string name, CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);
        public Task DeleteAsync(string accountId, string name, CancellationToken cancellationToken = default)
        {
            Deleted.Add((accountId, name));
            return Task.CompletedTask;
        }
    }
}
