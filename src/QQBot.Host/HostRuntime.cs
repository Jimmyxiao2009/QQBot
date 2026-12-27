using System.Collections.Concurrent;
using System.Text.Json;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Host.Configuration;
using QQBot.Host.Connections;
using QQBot.Host.Events;
using QQBot.Host.Logging;
using QQBot.Host.Management;
using QQBot.Host.Metrics;
using QQBot.Host.Storage;
using QQBot.Host.Supervision;

namespace QQBot.Host;

public sealed record HostSnapshot(string Version, DateTimeOffset StartedAtUtc, long UptimeSeconds, bool ManagementRunning,
    bool ProtocolConfigured, IReadOnlyList<AccountSummary> Accounts, IReadOnlyList<ConnectionSummary> Connections, HostMetricsSnapshot Metrics);
public sealed record AccountSummary(string Id, string State, bool Enabled, bool Online, int ReconnectAttempt, string? LastError);
public sealed record ConnectionSummary(string Id, string AccountId, string Kind, bool Enabled, string State, string Target = "", string? Error = null);

/// <summary>Owns account supervisors, the unified connector registry and management listener.</summary>
public sealed class HostRuntime : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, AccountSupervisor> _supervisors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IOneBotConnection> _connections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IAccountEventPublisher> _accountEventPublishers = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<Task> _backgroundTasks = new();
    private readonly object _configurationGate = new();
    private readonly object _stopGate = new();
    private Task? _stopTask;
    private Func<string, IAccountEventPublisher>? _accountPublisherFactory;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _eventPump;
    private readonly Task _metricsPump;
    private LocalManagementServer? _management;
    private int _started;

    internal HostRuntime(HostConfiguration configuration, string configPath, Func<AccountId, IQQProtocol> protocolFactory, bool protocolConfigured,
        BoundedStructuredLog log, HostMetrics metrics, ISecureCredentialStore credentials, SqliteAccountStore accounts,
        IEnumerable<IOneBotConnection> connections, Func<AccountId, string, JsonElement, CancellationToken, Task<JsonElement>>? apiInvoker,
        Func<object?>? nativeDiagnostics, Action<HostEvent>? eventSink)
    {
        Configuration = configuration;
        ConfigPath = configPath;
        ProtocolFactory = protocolFactory;
        ProtocolConfigured = protocolConfigured;
        Log = log;
        Metrics = metrics;
        Credentials = credentials;
        AccountStore = accounts;
        ApiInvoker = apiInvoker;
        NativeDiagnostics = nativeDiagnostics;
        StartedAtUtc = DateTimeOffset.UtcNow;
        foreach (var connection in connections) RegisterConnection(connection);
        foreach (var account in configuration.Accounts) AddSupervisor(account);
        _eventPump = PumpEventsAsync(eventSink);
        _metricsPump = PumpMetricsAsync();
    }

    public HostConfiguration Configuration { get; }
    public string ConfigPath { get; }
    public BoundedStructuredLog Log { get; }
    public HostMetrics Metrics { get; }
    public ISecureCredentialStore Credentials { get; }
    public SqliteAccountStore AccountStore { get; }
    public bool ProtocolConfigured { get; }
    internal Func<AccountId, IQQProtocol> ProtocolFactory { get; }
    internal Func<AccountId, string, JsonElement, CancellationToken, Task<JsonElement>>? ApiInvoker { get; }
    internal Func<object?>? NativeDiagnostics { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public System.Threading.Channels.ChannelReader<HostEvent> Events { get; private set; } = null!;

    internal void InitializeEventChannel(System.Threading.Channels.Channel<HostEvent> channel) => Events = channel.Reader;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("Host runtime can only be started once.");
        _management = new LocalManagementServer(Configuration.Management, new HostCommandHandler(this), new ManagementTokenProvider(Configuration.Management.TokenFile), Metrics);
        await _management.StartAsync(cancellationToken);
        try
        {
            var startups = _supervisors.Values
                .Where(x => x.State == QQBot.Core.State.AccountState.Created && Configuration.Accounts.First(a => a.Id == x.Id.Value).Enabled)
                .Select(async supervisor =>
                {
                    try
                    {
                        await supervisor.StartAsync(cancellationToken);
                        await supervisor.WaitUntilInitializedAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        Log.Write("error", "account", "Account startup failed; sibling accounts continue independently.", new Dictionary<string, string?> { ["account"] = supervisor.Id.Value, ["error"] = ex.Message });
                    }
                });
            await Task.WhenAll(startups);
        }
        catch
        {
            await _management.StopAsync();
            throw;
        }
        try
        {
            var enabledConnections = _connections.Values
                .Where(connection => Configuration.Connections.FirstOrDefault(x => x.Id == connection.ConnectionId)?.Enabled == true)
                .ToArray();
            var connectionFailures = new List<(IOneBotConnection Connection, Exception Error)>();
            foreach (var connection in enabledConnections)
            {
                try { await connection.StartAsync(_lifetime.Token); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex) { connectionFailures.Add((connection, ex)); }
            }
            if (enabledConnections.Length > 0 && connectionFailures.Count == enabledConnections.Length)
            {
                var failure = new AggregateException("All enabled OneBot connections failed to start.", connectionFailures.Select(x => x.Error));
                foreach (var connection in enabledConnections)
                {
                    try { await connection.StopAsync(CancellationToken.None); }
                    catch (Exception stopError) { Log.Write("warn", "connection", "Connection cleanup after startup failure also failed.", new Dictionary<string, string?> { ["connection"] = connection.ConnectionId, ["error"] = stopError.Message }); }
                }
                await Task.WhenAll(_supervisors.Values.Select(x => x.StopAsync()));
                await _management.StopAsync();
                throw failure;
            }
            foreach (var item in connectionFailures)
            {
                var connectionFailure = item.Error as AggregateException ?? new AggregateException(item.Error);
                foreach (var ex in connectionFailure.Flatten().InnerExceptions)
                    Log.Write("error", "connection", "Connection startup failed; sibling connections continue independently.", new Dictionary<string, string?> { ["connection"] = item.Connection.ConnectionId, ["error"] = ex.Message });
            }
        }
        catch
        {
            await _management.StopAsync();
            await Task.WhenAll(_supervisors.Values.Select(x => x.StopAsync()));
            throw;
        }
    }

    public Task StopAsync()
    {
        lock (_stopGate) return _stopTask ??= StopCoreAsync();
    }

    private async Task StopCoreAsync()
    {
        Interlocked.Exchange(ref _started, 0);
        await _lifetime.CancelAsync();
        if (_management is not null) await _management.StopAsync();
        await Task.WhenAll(_supervisors.Values.Select(x => x.StopAsync()));
        await Task.WhenAll(_connections.Values.Select(x => x.StopAsync(CancellationToken.None)));
        await Task.WhenAll(_backgroundTasks.ToArray());
    }

    public HostSnapshot Snapshot() => new("0.1.0-alpha.1", StartedAtUtc, (long)(DateTimeOffset.UtcNow - StartedAtUtc).TotalSeconds,
        _started == 1, ProtocolConfigured, AccountSnapshots(), ConnectionSnapshots(), Metrics.Snapshot());

    private IReadOnlyList<AccountSummary> AccountSnapshots()
    {
        lock (_configurationGate)
            return _supervisors.Values.Select(x => new AccountSummary(x.Id.Value, x.State.ToString(), Configuration.Accounts.FirstOrDefault(a => a.Id == x.Id.Value)?.Enabled ?? false, x.IsOnline, x.ReconnectAttempt, x.LastError)).OrderBy(x => x.Id).ToList();
    }

    public object Diagnostics()
    {
        var native = NativeDiagnostics?.Invoke();
        return new
        {
            configPath = ConfigPath,
            configValid = true,
            dataDirectory = Path.GetDirectoryName(AccountStore.RootDirectory),
            managementListen = Configuration.Management.Listen,
            managementTokenFile = Configuration.Management.TokenFile,
            storage = new { accountsDatabase = Path.Combine(AccountStore.RootDirectory, "accounts.db"), schemaVersion = 1 },
            credentialStore = new { requested = Configuration.Security.CredentialStore, active = Credentials is PlatformCredentialStore platform ? platform.Mode : "unknown", headlessKeyFileAllowed = Configuration.Security.AllowHeadlessKeyFile },
            native = native ?? new { status = "not_configured", message = "No native diagnostics provider registered; native availability is unknown." },
            protocolConfigured = ProtocolConfigured,
            connectionHostsConfigured = _connections.Count,
            limitations = new[] { "QQ protocol is supplied by IQQProtocol; Host never emulates QQ authentication.", "Resource connections pin validated DNS addresses; TLS host/SNI remains the original URL." }
        };
    }

    public IReadOnlyList<ConnectionSummary> ConnectionSnapshots()
    {
        lock (_configurationGate)
            return Configuration.Connections.Select(config => new ConnectionSummary(config.Id, config.AccountId, config.Kind, config.Enabled,
                _connections.TryGetValue(config.Id, out var connection) ? connection.State : "not_configured",
                config.OneBot?.Forward?.Listen ?? config.OneBot?.ReverseWebSockets.FirstOrDefault()?.Url ?? config.OneBot?.HttpPost.FirstOrDefault()?.Url ?? config.Qqwp?.Gateway ?? "",
                connection?.LastError)).ToList();
    }

    internal IReadOnlyList<AccountConfiguration> AccountConfigurations() { lock (_configurationGate) return Configuration.Accounts.ToArray(); }
    internal JsonElement ExportConfiguration() { lock (_configurationGate) return JsonSerializer.SerializeToElement(Configuration); }
    internal void MutateConfiguration(Action mutate)
    {
        lock (_configurationGate) { mutate(); ConfigurationLoaderValidationAndPersist(); }
    }

    internal void AddSupervisor(AccountConfiguration account)
    {
        var accountDirectory = AccountStore.AccountDirectory(AccountId.Create(account.Id));
        Directory.CreateDirectory(accountDirectory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(accountDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (_accountPublisherFactory is not null && !_accountEventPublishers.ContainsKey(account.Id))
            RegisterAccountEventPublisher(account.Id, _accountPublisherFactory(account.Id));
        _supervisors[account.Id] = new AccountSupervisor(account, ProtocolFactory, Log, Metrics, Publish, PublishAccountEvent);
        _backgroundTasks.Add(PersistAccountAsync(account));
    }

    internal void RegisterConnection(IOneBotConnection connection)
    {
        if (!Configuration.Connections.Any(x => x.Id == connection.ConnectionId))
            throw new InvalidOperationException($"Connection host '{connection.ConnectionId}' has no matching configuration.");
        _connections[connection.ConnectionId] = connection;
        connection.StateChanged += (_, _) => NotifyConnectionState(connection);
    }

    public void RegisterAccountEventPublisher(string accountId, IAccountEventPublisher publisher)
    {
        AccountId.Create(accountId);
        ArgumentNullException.ThrowIfNull(publisher);
        if (!_accountEventPublishers.TryAdd(accountId, publisher))
            throw new InvalidOperationException("An account event publisher is already registered.");
    }

    internal void ConfigureAccountEventPublisherFactories(IEnumerable<Func<HostRuntime, string, IAccountEventPublisher>> factories)
    {
        var registered = factories.ToList();
        if (registered.Count == 0) return;
        _accountPublisherFactory = accountId => new CompositeAccountEventPublisher(registered.Select(factory => factory(this, accountId)));
        foreach (var account in Configuration.Accounts)
            if (!_accountEventPublishers.ContainsKey(account.Id)) RegisterAccountEventPublisher(account.Id, _accountPublisherFactory(account.Id));
    }

    private void PublishAccountEvent(BotEvent botEvent)
    {
        if (_accountEventPublishers.TryGetValue(botEvent.AccountId.Value, out var publisher)) publisher.TryPublish(botEvent);
    }

    private void NotifyConnectionState(IOneBotConnection connection) =>
        _ = _management?.PublishNotificationAsync("connection.state", new { connectionId = connection.ConnectionId, accountId = connection.AccountId, state = connection.State, error = connection.LastError });

    private sealed class CompositeAccountEventPublisher(IEnumerable<IAccountEventPublisher> publishers) : IAccountEventPublisher
    {
        public bool TryPublish(BotEvent botEvent)
        {
            var published = false;
            foreach (var publisher in publishers) published |= publisher.TryPublish(botEvent);
            return published;
        }
    }

    private async Task PersistAccountAsync(AccountConfiguration account)
    {
        try
        {
            var existing = await AccountStore.FindAsync(AccountId.Create(account.Id));
            await AccountStore.UpsertAsync(new QQBot.Core.Models.AccountProfile(AccountId.Create(account.Id), existing?.Uin ?? "", account.DisplayName));
        }
        catch (Exception ex) { Log.Write("error", "storage", "Account metadata persistence failed.", new Dictionary<string, string?> { ["account"] = account.Id, ["error"] = ex.Message }); }
    }
    internal async Task RemoveSupervisorAsync(string id)
    {
        string[] connectionIds;
        lock (_configurationGate) connectionIds = Configuration.Connections.Where(x => x.AccountId == id).Select(x => x.Id).ToArray();
        foreach (var connectionId in connectionIds)
        {
            if (_connections.TryRemove(connectionId, out var connection)) await connection.StopAsync(CancellationToken.None);
        }
        if (_supervisors.TryRemove(id, out var supervisor)) await supervisor.DisposeAsync();
        await Task.WhenAll(_backgroundTasks.ToArray());
        if (_accountEventPublishers.TryRemove(id, out var publisher))
        {
            if (publisher is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (publisher is IDisposable disposable) disposable.Dispose();
        }
    }
    public async Task<QQBot.Core.State.LoginChallenge> LoginAsync(string id, bool restoreSession = false, CancellationToken ct = default)
    {
        var supervisor = GetSupervisor(id);
        if (restoreSession && supervisor.IsOnline)
            return new QQBot.Core.State.LoginChallenge { AccountId = AccountId.Create(id), Stage = QQBot.Core.State.LoginStage.Online, Message = "Account is already online." };
        return await supervisor.BeginLoginAsync(ct);
    }
    public async Task LogoutAsync(string id, CancellationToken cancellationToken = default)
    {
        await GetSupervisor(id).StopAsync().WaitAsync(cancellationToken);
        // Host intentionally does not depend on the Protocol assembly. Keep this
        // versioned key synchronized with SecureTicketStore.CredentialName.
        await Credentials.DeleteAsync(id, "qqbot.classic.tickets.v1", cancellationToken);
    }
    public async Task ReconnectAsync(string id, CancellationToken ct) => await GetSupervisor(id).ReconnectAsync(ct);
    private AccountSupervisor GetSupervisor(string id) => _supervisors.TryGetValue(id, out var supervisor) ? supervisor : throw new InvalidOperationException("Account not found.");
    internal void ConfigurationLoaderValidationAndPersist() => new AtomicConfigurationWriter().Write(Configuration, ConfigPath);
    internal async Task SaveConnectionAsync(JsonElement parameters, CancellationToken ct)
    {
        if (!parameters.TryGetProperty("connection", out var element)) throw new InvalidOperationException("Missing connection parameter.");
        ConnectionConfiguration connection;
        if (element.TryGetProperty("oneBot", out _) || element.TryGetProperty("forward", out _) || element.TryGetProperty("qqwp", out _))
            connection = ConfigurationLoader.ParseConnection(element.GetRawText());
        else
        {
            if (element.TryGetProperty("enabled", out var enabledValue) && enabledValue.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException("connection.enabled must be a boolean.");
            connection = new ConnectionConfiguration
            {
                Id = RequiredConnectionString(element, "id"),
                AccountId = RequiredConnectionString(element, "accountId"),
                Enabled = !element.TryGetProperty("enabled", out var enabled) || enabled.GetBoolean()
            };
            var kind = RequiredConnectionString(element, "kind").ToLowerInvariant();
            var target = RequiredConnectionString(element, "target");
            connection.OneBot = null;
            if (kind is "http" or "https" or "forward" or "onebot")
            {
                connection.Kind = "onebot";
                connection.OneBot = new OneBotTransportConfiguration { Forward = new ForwardTransportConfiguration { Listen = target } };
            }
            else if (kind is "ws" or "wss" or "reverse" or "reverse-ws" or "reverse-websocket")
            {
                connection.Kind = "onebot";
                connection.OneBot = new OneBotTransportConfiguration { Forward = new ForwardTransportConfiguration { Enabled = false }, ReverseWebSockets = [new ReverseWebSocketConfiguration { Id = connection.Id, Url = target }] };
            }
            else if (kind is "post" or "http-post")
            {
                connection.Kind = "onebot";
                connection.OneBot = new OneBotTransportConfiguration { Forward = new ForwardTransportConfiguration { Enabled = false }, HttpPost = [new HttpPostConfiguration { Id = connection.Id, Url = target }] };
            }
            else throw new InvalidOperationException($"Unsupported management connection kind '{kind}'.");
        }
        if (_connections.ContainsKey(connection.Id))
            throw new InvalidOperationException("Changing connection configuration requires restarting the Host after stopping its connection host.");
        string? tokenPath = null;
        if (element.TryGetProperty("accessToken", out var token) && token.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(token.GetString()))
        {
            var path = Path.Combine(Path.GetDirectoryName(AccountStore.RootDirectory)!, "security", "tokens", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(connection.Id))) + ".token");
            tokenPath = path;
            if (connection.OneBot is not null)
            {
                connection.OneBot.AccessTokenFile = path;
                if (connection.OneBot.Forward is not null) connection.OneBot.Forward.AccessTokenFile = path;
                foreach (var reverse in connection.OneBot.ReverseWebSockets) reverse.AccessTokenFile = path;
                foreach (var post in connection.OneBot.HttpPost) post.AccessTokenFile = path;
            }
        }
        var candidate = JsonSerializer.Deserialize<HostConfiguration>(JsonSerializer.Serialize(Configuration)) ?? throw new InvalidOperationException("Could not copy configuration.");
        var index = candidate.Connections.FindIndex(x => x.Id == connection.Id);
        if (index < 0) candidate.Connections.Add(connection); else candidate.Connections[index] = connection;
        ConfigurationLoader.Validate(candidate);
        if (tokenPath is not null) await WriteProtectedTokenFileAsync(tokenPath, token.GetString()!, ct);
        lock (_configurationGate)
        {
            Configuration.Connections = candidate.Connections;
            ConfigurationLoaderValidationAndPersist();
        }
    }

    private static string RequiredConnectionString(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
        ? value.GetString()! : throw new InvalidOperationException($"Missing connection.{name}.");

    private static async Task WriteProtectedTokenFileAsync(string path, string token, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = OperatingSystem.IsWindows()
                ? new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.WriteThrough }
                : new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.WriteThrough, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };
            await using (var stream = new FileStream(temp, options))
            {
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(token + "\n"), ct);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal Task StartConnectionAsync(string id, CancellationToken ct)
    {
        if (!_connections.TryGetValue(id, out var connection)) throw new InvalidOperationException("No unified OneBot connection host is configured for this connection.");
        return connection.StartAsync(ct);
    }
    internal Task StopConnectionAsync(string id, CancellationToken ct)
    {
        if (!_connections.TryGetValue(id, out var connection)) throw new InvalidOperationException("No unified OneBot connection host is configured for this connection.");
        return connection.StopAsync(ct);
    }

    private void Publish(HostEvent hostEvent)
    {
        HostEventWriter?.Writer.TryWrite(hostEvent);
        if (_management is null) return;
        switch (hostEvent)
        {
            case AccountStateHostEvent state:
                _ = _management.PublishNotificationAsync("account.state", new { accountId = state.AccountId.Value, state = state.State.ToString(), error = state.Error });
                break;
            case LoginChallengeHostEvent challenge:
                _ = _management.PublishNotificationAsync("account.login-challenge", new
                {
                    accountId = challenge.AccountId.Value,
                    stage = challenge.Challenge.Stage.ToString(),
                    expiresAt = challenge.Challenge.ExpiresAt,
                    message = challenge.Challenge.Message,
                    qrCodePngBase64 = challenge.Challenge.QrCodePng is null ? null : Convert.ToBase64String(challenge.Challenge.QrCodePng)
                });
                break;
            case BotEventHostEvent bot:
                _ = _management.PublishNotificationAsync("onebot.event", new { accountId = bot.Event.AccountId.Value, eventKey = bot.Event.EventKey, deliveryKind = bot.Event.DeliveryKind.ToString(), eventType = bot.Event.GetType().Name });
                break;
            case LogHostEvent log:
                _ = _management.PublishNotificationAsync("log", log.Entry);
                break;
            case MetricsHostEvent metrics:
                _ = _management.PublishNotificationAsync("metrics", metrics.Metrics);
                break;
        }
    }
    internal System.Threading.Channels.Channel<HostEvent>? HostEventWriter { get; private set; }
    internal void SetEventWriter(System.Threading.Channels.Channel<HostEvent> writer) => HostEventWriter = writer;

    private async Task PumpEventsAsync(Action<HostEvent>? sink)
    {
        try
        {
            await foreach (var entry in Log.ChannelReader.ReadAllAsync(_lifetime.Token))
            {
                var hostEvent = new LogHostEvent(entry);
                Publish(hostEvent);
                sink?.Invoke(hostEvent);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private async Task PumpMetricsAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(_lifetime.Token)) Publish(new MetricsHostEvent(Metrics.Snapshot()));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        foreach (var supervisor in _supervisors.Values) await supervisor.DisposeAsync();
        if (_management is not null) await _management.DisposeAsync();
        await Task.WhenAll(_eventPump, _metricsPump);
        foreach (var publisher in _accountEventPublishers.Values)
        {
            if (publisher is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (publisher is IDisposable disposable) disposable.Dispose();
        }
        await Log.DrainAsync();
        Log.Dispose();
        AccountStore.Dispose();
        _lifetime.Dispose();
    }
}
