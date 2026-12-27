using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Core.Storage;
using QQBot.Host;
using QQBot.Host.Connections;
using QQBot.Host.Events;
using QQBot.Host.OneBot;
using QQBot.Host.Resources;
using QQBot.Native;
using QQBot.OneBot;
using QQBot.Protocol;
using QQBot.Protocol.Network;
using QQBot.Transport;

namespace QQBot.Cli;

/// <summary>Real protocol composition. No login success is simulated; native failures remain visible.</summary>
public sealed class CliComposition : IDisposable
{
    private readonly string _dataDirectory;
    private readonly HttpClient _http;
    private HostRuntime? _runtime;
    private readonly ConcurrentDictionary<AccountId, Lazy<ProtocolEntry>> _protocols = new();
    private readonly ConcurrentDictionary<AccountId, Lazy<AccountResources>> _accounts = new();
    private readonly ConcurrentDictionary<AccountId, OneBotAccountEventHub> _hubs = new();
    private readonly Lazy<SqliteDatabase> _messageDatabase;
    private readonly SafeResourceLoader _resources;

    private CliComposition(HostApplicationBuilder builder, HttpClient http)
    {
        _dataDirectory = builder.DataDirectory;
        _http = http;
        _messageDatabase = new(() => new SqliteDatabase(Path.Combine(_dataDirectory, "storage", "onebot-message-ids.db")));
        _resources = new SafeResourceLoader(builder.Configuration.Resources);
    }

    public static CliComposition Create(HostApplicationBuilder builder)
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None
        })
        { Timeout = TimeSpan.FromSeconds(15) };
        var composition = new CliComposition(builder, http);

        builder.UseProtocolFactory((runtime, accountId) =>
        {
            composition._runtime = runtime;
            return composition.GetProtocol(runtime, accountId);
        });
        // Supervisor is the sole protocol.Events consumer. It synchronously fans realtime
        // BotEvents out to this per-account publisher; no second channel consumer exists.
        builder.AddAccountEventPublisherFactory((runtime, accountId) =>
        {
            composition._runtime = runtime;
            var account = AccountId.Create(accountId);
            return new AccountEventPublisher(composition.GetAccountResources(runtime, account).Projector);
        });
        foreach (var configuration in builder.Configuration.Connections.Where(x => x.Kind.Equals("onebot", StringComparison.OrdinalIgnoreCase)))
        {
            builder.AddConnectionFactory(runtime =>
            {
                composition._runtime = runtime;
                var account = AccountId.Create(configuration.AccountId);
                var resources = composition.GetAccountResources(runtime, account);
                var hub = composition._hubs.GetOrAdd(account, _ => new OneBotAccountEventHub(resources.Projector));
                return UnifiedOneBotConnection.FromConfiguration(configuration, resources.Api, resources.Projector,
                    resources.QuickOperations, selfId: null, stateSink: new CliTransportStateSink(runtime.Log), accountEvents: hub);
            });
        }
        builder.UseApiInvoker(async (accountId, action, parameters, cancellationToken) =>
        {
            var runtime = composition._runtime ?? throw new InvalidOperationException("Host runtime stores are not available.");
            var resources = composition.GetAccountResources(runtime, accountId);
            var response = await resources.Api.HandleAsync(new OneBotRequest
            {
                Action = action,
                Params = parameters,
                CancellationToken = cancellationToken
            }, cancellationToken);
            if (response.Status is not ("ok" or "async")) throw new InvalidOperationException(response.Wording);
            return response.Data?.Clone() ?? JsonSerializer.SerializeToElement<object?>(null);
        });
        return composition;
    }

    private AccountResources GetAccountResources(HostRuntime runtime, AccountId accountId)
    {
        return _accounts.GetOrAdd(accountId, id => new Lazy<AccountResources>(() =>
        {
            var protocol = GetProtocol(runtime, id);
            var ids = new MessageIdStore(_messageDatabase.Value);
            var projector = new OneBotEventProjector(protocol, id, ids, _resources, capacity: 1024,
                deduplicationWindow: 4096, onError: exception =>
                runtime.Log.Write("error", "onebot.event", "OneBot event projection failed; the event was isolated.",
                    new Dictionary<string, string?> { ["account"] = id.Value, ["error"] = exception.Message }));
            var queue = new BoundedOneBotBackgroundQueue(runtime.Log);
            return new AccountResources(protocol, ids, projector,
                new QQBotOneBotApiHandler(protocol, id, ids, _resources, queue),
                new QQBotOneBotQuickOperationHandler(protocol, id, ids, _resources), queue);
        })).Value;
    }

    private IQQProtocol GetProtocol(HostRuntime runtime, AccountId accountId)
    {
        return _protocols.GetOrAdd(accountId, id => new Lazy<ProtocolEntry>(() =>
        {
            // Each account has independent device identity and signer state. The account id
            // is hashed so configuration identifiers never become filesystem path components.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.Value))).ToLowerInvariant();
            var signer = new NativeSignerSession(new FileDeviceMaterialStore(
                Path.Combine(_dataDirectory, "security", "accounts", hash, "device-material.bin")));
            var crypto = new NativeQqCrypto(signer);
            var protocol = new QqProtocol(id, crypto, () => new SsoTransport(crypto),
                runtime.AccountStore, new ProtocolCredentialStore(runtime.Credentials), _http);
            return new ProtocolEntry(signer, protocol);
        })).Value.Protocol;
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var hub in _hubs.Values) hub.DisposeAsync().AsTask().GetAwaiter().GetResult();
        foreach (var account in _accounts.Values)
            if (account.IsValueCreated)
            {
                account.Value.BackgroundQueue.Dispose();
                account.Value.Projector.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        foreach (var entry in _protocols.Values)
            if (entry.IsValueCreated) entry.Value.Signer.Dispose();
        _resources.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (_messageDatabase.IsValueCreated) _messageDatabase.Value.Dispose();
    }

    /// <summary>Drains accepted _async work before the Host stops account protocols.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        foreach (var account in _accounts.Values)
            if (account.IsValueCreated)
                await account.Value.BackgroundQueue.StopAsync(cancellationToken);
        foreach (var account in _accounts.Values)
            if (account.IsValueCreated)
                await account.Value.Projector.DisposeAsync();
    }

    private sealed record ProtocolEntry(NativeSignerSession Signer, IQQProtocol Protocol);

    private sealed class ProtocolCredentialStore(QQBot.Host.Storage.ISecureCredentialStore inner)
        : QQBot.Core.Security.ISecureCredentialStore
    {
        public async Task<string?> GetAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default)
        {
            var bytes = await inner.GetAsync(accountId.Value, credentialName, cancellationToken);
            return bytes is null ? null : Encoding.UTF8.GetString(bytes);
        }

        public Task SetAsync(AccountId accountId, string credentialName, string value, CancellationToken cancellationToken = default) =>
            inner.SetAsync(accountId.Value, credentialName, Encoding.UTF8.GetBytes(value), cancellationToken);

        public Task DeleteAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(accountId.Value, credentialName, cancellationToken);
    }

    private sealed record AccountResources(IQQProtocol Protocol, MessageIdStore Ids, OneBotEventProjector Projector,
        QQBotOneBotApiHandler Api, QQBotOneBotQuickOperationHandler QuickOperations,
        BoundedOneBotBackgroundQueue BackgroundQueue);

    private sealed class AccountEventPublisher(OneBotEventProjector projector) : IAccountEventPublisher
    {
        // The small wrapper keeps CLI composition independent from the Host's concrete projector type.
        public bool TryPublish(BotEvent botEvent) => projector.TryPublish(botEvent);
    }

    private sealed class CliTransportStateSink(QQBot.Host.Logging.BoundedStructuredLog log) : ITransportStateSink
    {
        public void Publish(TransportStateChanged state)
        {
            var level = state.Connected ? "info" : "warn";
            log.Write(level, "connection", state.Error is null ? "Transport state changed." : "Transport reported an error or dropped events.",
                new Dictionary<string, string?> { ["endpoint"] = state.EndpointId, ["kind"] = state.Kind, ["connected"] = state.Connected ? "true" : "false", ["error"] = state.Error });
        }
    }
}
