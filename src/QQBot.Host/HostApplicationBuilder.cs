using System.Runtime.InteropServices;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Host.Configuration;
using QQBot.Host.Connections;
using QQBot.Host.Events;
using QQBot.Host.Logging;
using QQBot.Host.Management;
using QQBot.Host.Metrics;
using QQBot.Host.Storage;

namespace QQBot.Host;

/// <summary>Composition root shared by CLI and Desktop. It does not invent a QQ protocol implementation.</summary>
public sealed class HostApplicationBuilder
{
    private readonly HostConfiguration _configuration;
    private readonly string _configPath;
    private readonly string _dataDirectory;
    private Func<AccountId, IQQProtocol>? _protocol;
    private Func<HostRuntime, AccountId, IQQProtocol>? _runtimeProtocol;
    private Func<AccountId, string, System.Text.Json.JsonElement, CancellationToken, Task<System.Text.Json.JsonElement>>? _apiInvoker;
    private Func<object?>? _nativeDiagnostics;
    private readonly List<IOneBotConnection> _connections = [];
    private readonly List<Func<HostRuntime, IOneBotConnection>> _connectionFactories = [];
    private readonly List<Func<HostRuntime, string, IAccountEventPublisher>> _accountEventPublisherFactories = [];

    public HostApplicationBuilder(string? configPath = null, string? dataDirectory = null)
    {
        var configuredData = dataDirectory ?? Environment.GetEnvironmentVariable("QQBOT_DATA_DIR");
        _dataDirectory = Path.GetFullPath(configuredData ?? Path.GetDirectoryName(Path.GetFullPath(configPath ?? Environment.GetEnvironmentVariable("QQBOT_CONFIG") ?? "config.json"))!);
        _configPath = Path.GetFullPath(configPath ?? Environment.GetEnvironmentVariable("QQBOT_CONFIG") ?? Path.Combine(_dataDirectory, "config.json"));
        _configuration = ConfigurationLoader.Load(_configPath);
        if (!string.IsNullOrWhiteSpace(configuredData))
        {
            if (_configuration.Management.TokenFile == Path.Combine(Path.GetDirectoryName(_configPath)!, "./management.token") || _configuration.Management.TokenFile == Path.Combine(Path.GetDirectoryName(_configPath)!, "management.token"))
                _configuration.Management.TokenFile = Path.Combine(_dataDirectory, "management.token");
            if (_configuration.Logging.Directory == Path.Combine(Path.GetDirectoryName(_configPath)!, "./logs") || _configuration.Logging.Directory == Path.Combine(Path.GetDirectoryName(_configPath)!, "logs"))
                _configuration.Logging.Directory = Path.Combine(_dataDirectory, "logs");
        }
        if (_configuration.Management.Listen == "pipe:qqbot" && !OperatingSystem.IsWindows())
            _configuration.Management.Listen = "unix:" + Path.Combine(_dataDirectory, "qqbot.sock");
        if (OperatingSystem.IsWindows() && _configuration.Management.Listen == "pipe:qqbot")
            _configuration.Management.Listen = "tcp:127.0.0.1:6700";
    }

    public HostConfiguration Configuration => _configuration;
    public string ConfigPath => _configPath;
    public string DataDirectory => _dataDirectory;
    public HostApplicationBuilder UseProtocol(Func<AccountId, IQQProtocol> factory) { _protocol = factory ?? throw new ArgumentNullException(nameof(factory)); return this; }
    /// <summary>Resolves a protocol after runtime stores have been constructed.</summary>
    public HostApplicationBuilder UseProtocolFactory(Func<HostRuntime, AccountId, IQQProtocol> factory)
    {
        _runtimeProtocol = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }
    public HostApplicationBuilder UseApiInvoker(Func<AccountId, string, System.Text.Json.JsonElement, CancellationToken, Task<System.Text.Json.JsonElement>> invoker) { _apiInvoker = invoker; return this; }
    public HostApplicationBuilder UseNativeDiagnostics(Func<object?> diagnostics) { _nativeDiagnostics = diagnostics; return this; }
    public HostApplicationBuilder AddConnection(IOneBotConnection connection) { _connections.Add(connection); return this; }
    public HostApplicationBuilder AddConnectionFactory(Func<HostRuntime, IOneBotConnection> factory) { _connectionFactories.Add(factory); return this; }
    public HostApplicationBuilder AddAccountEventPublisherFactory(Func<HostRuntime, string, IAccountEventPublisher> factory)
    {
        _accountEventPublisherFactories.Add(factory);
        return this;
    }

    public HostRuntime Build()
    {
        ConfigurationLoader.Validate(_configuration);
        Directory.CreateDirectory(_dataDirectory);
        var data = _dataDirectory;
        var writer = new AtomicConfigurationWriter();
        if (!File.Exists(_configPath)) writer.Write(_configuration, _configPath);
        var log = new BoundedStructuredLog(_configuration.Logging);
        var metrics = new HostMetrics();
        var credentials = new PlatformCredentialStore(Path.Combine(data, "security"), _configuration.Security);
        var accountStore = new SqliteAccountStore(Path.Combine(data, "storage"), credentials);
        HostRuntime? resolvingRuntime = null;
        Func<AccountId, IQQProtocol> factory = id => _protocol is not null ? _protocol(id)
            : _runtimeProtocol is not null ? _runtimeProtocol(resolvingRuntime!, id)
            : throw new InvalidOperationException("QQ protocol is not configured. Register IQQProtocol with HostApplicationBuilder.UseProtocol or UseProtocolFactory before starting accounts.");
        var channel = System.Threading.Channels.Channel.CreateBounded<HostEvent>(new System.Threading.Channels.BoundedChannelOptions(2048)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false
        });
        var runtime = new HostRuntime(_configuration, _configPath, factory, _protocol is not null || _runtimeProtocol is not null, log, metrics, credentials, accountStore, _connections, _apiInvoker, _nativeDiagnostics, null)
        {
            HostEventWriter = channel
        };
        resolvingRuntime = runtime;
        runtime.ConfigureAccountEventPublisherFactories(_accountEventPublisherFactories);
        foreach (var connectionFactory in _connectionFactories) runtime.RegisterConnection(connectionFactory(runtime));
        runtime.InitializeEventChannel(channel);
        return runtime;
    }

    /// <summary>Runs a caller-composed builder until SIGTERM/Ctrl+C, then stops IPC before account supervisors.</summary>
    public static async Task<int> RunAsync(Func<HostApplicationBuilder, HostRuntime> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        using var stopping = new CancellationTokenSource();
        using var sigterm = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stopping.Cancel();
        });
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopping.Cancel(); };
        await using var runtime = build(new HostApplicationBuilder());
        try
        {
            await runtime.StartAsync();
            await Task.Delay(Timeout.Infinite, stopping.Token);
            return 0;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return 0; }
        finally { await runtime.StopAsync(); }
    }
}
