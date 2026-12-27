using System.Collections.Concurrent;
using System.Net;
using QQBot.Host.Configuration;
using QQBot.Transport;
using HostHttpPostConfiguration = QQBot.Host.Configuration.HttpPostConfiguration;
using HostReverseWebSocketConfiguration = QQBot.Host.Configuration.ReverseWebSocketConfiguration;
using TransportHttpPostConfiguration = QQBot.Transport.HttpPostConfiguration;
using TransportReverseWebSocketConfiguration = QQBot.Transport.ReverseWebSocketConfiguration;

namespace QQBot.Host.Connections;

/// <summary>
/// Binds one account to one unified HTTP + forward-WebSocket listener and any number of
/// independently supervised reverse-WebSocket/HTTP-POST targets. The account event source and
/// any externally supplied hub are never disposed by this connection.
/// </summary>
public sealed class UnifiedOneBotConnection : IOneBotConnection
{
    private readonly ConnectionConfiguration _configuration;
    private readonly OneBotTransportConfiguration _oneBot;
    private readonly IOneBotApiHandler _apiHandler;
    private readonly IOneBotQuickOperationHandler? _quickHandler;
    private readonly long? _selfId;
    private readonly ConnectionStateSink _stateSink;
    private readonly ConcurrentBag<Exception> _startupErrors = [];
    private readonly OneBotAccountEventHub? _sharedHub;
    private readonly OneBotAccountEventHub? _ownedHub;
    private readonly List<IAsyncDisposable> _endpoints = [];
    private readonly List<OneBotEventSubscription> _subscriptions = [];
    private readonly object _lifecycleGate = new();
    private bool _startCalled;
    private TaskCompletionSource? _stopCompletion;

    private UnifiedOneBotConnection(ConnectionConfiguration configuration, IOneBotApiHandler apiHandler,
        IOneBotEventSource eventSource, IOneBotQuickOperationHandler? quickHandler, long? selfId,
        ITransportStateSink? stateSink, OneBotAccountEventHub? accountEvents)
    {
        if (string.IsNullOrWhiteSpace(configuration.Id)) throw new ArgumentException("Connection id is required.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(configuration.AccountId)) throw new ArgumentException("Connection account id is required.", nameof(configuration));
        if (!string.Equals(configuration.Kind, "onebot", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("UnifiedOneBotConnection only supports the onebot kind.", nameof(configuration));
        _configuration = configuration;
        _oneBot = configuration.OneBot ?? throw new ArgumentException("OneBot transport settings are required.", nameof(configuration));
        _apiHandler = apiHandler ?? throw new ArgumentNullException(nameof(apiHandler));
        ArgumentNullException.ThrowIfNull(eventSource);
        _quickHandler = quickHandler;
        _selfId = selfId;
        _stateSink = new ConnectionStateSink(ConnectionId, stateSink ?? NullTransportStateSink.Instance, ReportState);
        _sharedHub = accountEvents;
        _ownedHub = accountEvents is null ? new OneBotAccountEventHub(eventSource) : null;
    }

    public string ConnectionId => _configuration.Id;
    public string AccountId => _configuration.AccountId;

    /// <summary>stopped, starting, running, degraded, stopping, or failed.</summary>
    public string State => _stateSink.State;
    public string? LastError => _stateSink.LastError;
    public event EventHandler? StateChanged;

    private void ReportState(string state, string? error) => StateChanged?.Invoke(this, EventArgs.Empty);

    public static IOneBotConnection FromConfiguration(ConnectionConfiguration configuration,
        IOneBotApiHandler apiHandler, IOneBotEventSource eventSource,
        IOneBotQuickOperationHandler? quickHandler, long? selfId = null,
        ITransportStateSink? stateSink = null, OneBotAccountEventHub? accountEvents = null) =>
        new UnifiedOneBotConnection(configuration, apiHandler, eventSource, quickHandler, selfId, stateSink, accountEvents);

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            if (_startCalled || _stopCompletion is not null)
                throw new InvalidOperationException("A unified connection can be started only once.");
            _startCalled = true;
            _stateSink.BeginStart();
        }

        try { await StartCoreAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hub = _sharedHub ?? _ownedHub!;

        if (_oneBot.Forward is { Enabled: true } forward)
        {
            var id = ConnectionId + ":forward";
            try
            {
                var subscription = Rent(hub);
                OneBotHttpServer? server = null;
                try
                {
                    server = await CreateForwardServerAsync(forward, subscription, cancellationToken).ConfigureAwait(false);
                    _endpoints.Add(server);
                    await server.StartAsync(cancellationToken).ConfigureAwait(false);
                    _stateSink.RecordStarted();
                    _stateSink.Publish(new TransportStateChanged(id, "forward", true, null, DateTimeOffset.UtcNow));
                }
                catch
                {
                    if (server is not null)
                    {
                        try { await server.DisposeAsync().ConfigureAwait(false); }
                        catch (Exception ex) { _stateSink.RecordFailure(id, "forward", ex); }
                        _endpoints.Remove(server);
                    }
                    subscription.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordStartupFailure(id, "forward", ex);
            }
        }

        foreach (var reverse in _oneBot.ReverseWebSockets.Where(x => x.Enabled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = reverse.Id;
            try
            {
                var token = await AccessTokenFileReader.ReadAsync(reverse.AccessTokenFile, cancellationToken).ConfigureAwait(false);
                var transport = ToTransport(reverse, token);
                transport.Validate();
                if (string.Equals(reverse.Mode, "api", StringComparison.OrdinalIgnoreCase))
                {
                    var subscription = Rent(hub);
                    var endpoint = new ReverseWebSocketEndpoint(transport with { Mode = ReverseConnectionMode.Api },
                        _apiHandler, subscription, _stateSink, _selfId);
                    await StartTargetAsync(id, "reverse-ws", endpoint, subscription, cancellationToken).ConfigureAwait(false);
                }
                else if (string.Equals(reverse.Mode, "events", StringComparison.OrdinalIgnoreCase))
                {
                    var subscription = Rent(hub);
                    var endpoint = new ReverseEventStream(transport with { Mode = ReverseConnectionMode.Events },
                        subscription, _stateSink, _selfId);
                    await StartTargetAsync(id, "reverse-ws-events", endpoint, subscription, cancellationToken).ConfigureAwait(false);
                }
                else if (string.Equals(reverse.Mode, "universal", StringComparison.OrdinalIgnoreCase))
                {
                    var subscription = Rent(hub);
                    var endpoint = new ReverseWebSocketEndpoint(transport with { Mode = ReverseConnectionMode.Universal },
                        _apiHandler, subscription, _stateSink, _selfId);
                    await StartTargetAsync(id, "reverse-ws", endpoint, subscription, cancellationToken).ConfigureAwait(false);
                }
                else throw new InvalidOperationException("Reverse WebSocket mode must be universal, api, or events.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordStartupFailure(id, "reverse-ws", ex);
            }
        }

        foreach (var post in _oneBot.HttpPost.Where(x => x.Enabled))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = post.Id;
            try
            {
                var token = await AccessTokenFileReader.ReadAsync(post.AccessTokenFile, cancellationToken).ConfigureAwait(false);
                var transport = ToTransport(post, token);
                transport.Validate();
                // A slow HTTP POST consumer must not permanently lose subsequent events.
                var subscription = Rent(hub, disconnectOnOverflow: false, onDrop: () => _stateSink.RecordDrop(id));
                var endpoint = new HttpPostEventEndpoint(transport, subscription, _quickHandler, _stateSink);
                await StartTargetAsync(id, "http-post", endpoint, subscription, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordStartupFailure(id, "http-post", ex);
            }
        }

        _stateSink.FinishStart();
        if (!_startupErrors.IsEmpty)
            throw new AggregateException("One or more OneBot targets failed to start; other targets remain active.", _startupErrors.ToArray());
    }

    private async Task<OneBotHttpServer> CreateForwardServerAsync(ForwardTransportConfiguration forward,
        IOneBotEventSource events, CancellationToken cancellationToken)
    {
        var accessToken = await AccessTokenFileReader.ReadAsync(forward.AccessTokenFile, cancellationToken).ConfigureAwait(false);
        var http = new HttpListenerConfiguration
        {
            Listen = forward.Listen,
            AccessToken = accessToken,
            MaxRequestBytes = forward.MaxMessageBytes
        };
        var webSocket = new WebSocketListenerConfiguration
        {
            Listen = forward.Listen,
            AccessToken = accessToken,
            MaxRequestBytes = forward.MaxMessageBytes,
            MaxEventQueueBytes = forward.MaxMessageBytes
        };
        // OneBotHttpServer already serves HTTP and forward WS on the same Kestrel port.
        return new OneBotHttpServer(http, _apiHandler, events, webSocket);
    }

    private async Task StartTargetAsync(string id, string kind, IAsyncDisposable endpoint,
        OneBotEventSubscription subscription, CancellationToken cancellationToken)
    {
        try
        {
            switch (endpoint)
            {
                case OneBotHttpServer server: await server.StartAsync(cancellationToken).ConfigureAwait(false); break;
                case ReverseWebSocketEndpoint reverse: await reverse.StartAsync(cancellationToken).ConfigureAwait(false); break;
                case ReverseEventStream events: await events.StartAsync(cancellationToken).ConfigureAwait(false); break;
                case HttpPostEventEndpoint post: await post.StartAsync(cancellationToken).ConfigureAwait(false); break;
                default: throw new InvalidOperationException("Unknown OneBot endpoint type.");
            }
            _endpoints.Add(endpoint);
            _stateSink.RecordStarted();
        }
        catch
        {
            try { await endpoint.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { _stateSink.RecordFailure(id, kind, ex); }
            subscription.Dispose();
            throw;
        }
    }

    private OneBotEventSubscription Rent(OneBotAccountEventHub hub, bool disconnectOnOverflow = true, Action? onDrop = null)
    {
        var subscription = hub.Subscribe(disconnectOnOverflow: disconnectOnOverflow, onDrop: onDrop);
        _subscriptions.Add(subscription);
        return subscription;
    }

    private void RecordStartupFailure(string id, string kind, Exception ex)
    {
        _startupErrors.Add(ex);
        _stateSink.RecordFailure(id, kind, ex);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            if (_stopCompletion is not null) return _stopCompletion.Task;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopCompletion = completion;
            _stateSink.BeginStop();
            _ = StopCoreAsync(completion, cancellationToken);
            return completion.Task;
        }
    }

    private async Task StopCoreAsync(TaskCompletionSource completion, CancellationToken cancellationToken)
    {
        try
        {
            // Every target is stopped even when an earlier one faults or cancellation is requested.
            foreach (var endpoint in _endpoints.ToArray())
            {
                try
                {
                    await endpoint.DisposeAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _stateSink.RecordFailure("connection", "stop", new TimeoutException("Stop cancelled; remaining endpoints are still released independently."));
                }
                catch (Exception ex)
                {
                    _stateSink.RecordFailure("connection", "stop", ex);
                }
            }
            _endpoints.Clear();

            foreach (var subscription in _subscriptions) subscription.Dispose();
            _subscriptions.Clear();

            if (_ownedHub is not null)
            {
                try { await _ownedHub.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex) { _stateSink.RecordFailure("connection", "events", ex); }
            }
            _stateSink.FinishStop();
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            _stateSink.RecordFailure("connection", "stop", ex);
            _stateSink.FinishStop();
            completion.TrySetException(ex);
        }
    }

    private static TransportReverseWebSocketConfiguration ToTransport(HostReverseWebSocketConfiguration source, string? token) => new()
    {
        Id = source.Id,
        Url = source.Url,
        Enabled = source.Enabled,
        AccessToken = token,
        InitialDelay = TimeSpan.FromMilliseconds(source.Retry.InitialDelayMs),
        MaxDelay = TimeSpan.FromMilliseconds(source.Retry.MaxDelayMs),
        Jitter = source.Retry.Jitter,
        MaxAttempts = source.Retry.MaxAttempts,
        Multiplier = source.Retry.Multiplier,
        MaxMessageBytes = 1024 * 1024
    };

    private static TransportHttpPostConfiguration ToTransport(HostHttpPostConfiguration source, string? token)
    {
        // HTTP POST retries are finite because retrying inline blocks delivery of later events.
        // POST-specific semantics: zero means no retry (unlike reverse WebSocket's unlimited retry).
        if (source.Retry.MaxAttempts > 10)
            throw new InvalidOperationException("HTTP POST retry.maxAttempts must be between 0 and 10; zero disables retries.");
        return new TransportHttpPostConfiguration
        {
            Id = source.Id,
            Url = source.Url,
            Enabled = source.Enabled,
            Secret = token,
            InitialDelay = TimeSpan.FromMilliseconds(source.Retry.InitialDelayMs),
            MaxDelay = TimeSpan.FromMilliseconds(source.Retry.MaxDelayMs),
            Jitter = source.Retry.Jitter,
            Multiplier = source.Retry.Multiplier,
            MaxRetries = source.Retry.MaxAttempts,
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    private sealed class ConnectionStateSink(string connectionId, ITransportStateSink inner,
        Action<string, string?> stateChanged) : ITransportStateSink
    {
        private readonly ConcurrentDictionary<string, byte> _failures = new(StringComparer.Ordinal);
        private int _postDrops;
        private int _active;
        private int _started;
        private string _state = "stopped";
        private string? _lastError;

        public string State => Volatile.Read(ref _state);
        public string? LastError => _lastError;

        public void BeginStart()
        {
            _failures.Clear();
            Volatile.Write(ref _active, 0);
            Volatile.Write(ref _started, 0);
            SetState("starting");
        }

        public void RecordStarted() => Interlocked.Increment(ref _active);

        public void FinishStart()
        {
            Volatile.Write(ref _started, 1);
            Refresh();
        }

        public void BeginStop() => SetState("stopping");
        public void FinishStop() => SetState("stopped");

        public void RecordFailure(string id, string kind, Exception ex)
        {
            _failures.AddOrUpdate(Key(id, kind), 1, (_, _) => 1);
            Publish(new TransportStateChanged(id, kind, false, ex.Message, DateTimeOffset.UtcNow));
        }

        public void RecordDrop(string id)
        {
            var count = Interlocked.Increment(ref _postDrops);
            // Report the first drop and exponentially spaced totals, avoiding a log storm per event.
            if (count != 1 && (count & (count - 1)) != 0) return;
            Publish(new TransportStateChanged(id, "http-post-drop", false,
                $"HTTP POST event queue overflowed; dropped events so far: {count}.", DateTimeOffset.UtcNow));
        }

        public void Publish(TransportStateChanged state)
        {
            var key = Key(state.EndpointId, state.Kind);
            if (state.Connected) _failures.TryRemove(key, out _);
            else if (state.Error is not null) _failures.TryAdd(key, 1);
            if (!string.IsNullOrEmpty(state.Error)) _lastError = state.Error;
            else if (state.Connected) _lastError = null;
            try { inner.Publish(Scope(state)); }
            catch { /* Observers must never break transport supervision. */ }
            Refresh();
        }

        private TransportStateChanged Scope(TransportStateChanged state) =>
            state.EndpointId.StartsWith(connectionId + ":", StringComparison.Ordinal)
                ? state
                : state with { EndpointId = connectionId + ":" + state.EndpointId };

        private void Refresh()
        {
            if (Volatile.Read(ref _started) == 0 || Volatile.Read(ref _state) == "stopping" || Volatile.Read(ref _state) == "stopped") return;
            SetState(Volatile.Read(ref _active) == 0 ? "failed" : _failures.IsEmpty ? "running" : "degraded");
        }

        private void SetState(string state)
        {
            if (Volatile.Read(ref _state) == state) return;
            Volatile.Write(ref _state, state);
            try { stateChanged(state, _lastError); }
            catch { /* Management observers must never break transport supervision. */ }
        }

        private static string Key(string id, string kind) => id + "\n" + kind;
    }
}
