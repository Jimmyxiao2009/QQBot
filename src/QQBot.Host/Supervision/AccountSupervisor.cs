using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Host.Configuration;
using QQBot.Host.Events;
using QQBot.Host.Logging;
using QQBot.Host.Metrics;

namespace QQBot.Host.Supervision;

/// <summary>One lifecycle/retry loop per account. Sibling accounts are never linked to this cancellation scope.</summary>
public sealed class AccountSupervisor : IAsyncDisposable
{
    private readonly AccountConfiguration _configuration;
    private readonly Func<AccountId, IQQProtocol> _factory;
    private readonly BoundedStructuredLog _log;
    private readonly HostMetrics _metrics;
    private readonly Action<HostEvent> _publish;
    private readonly Action<BotEvent>? _publishAccountEvent;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private CancellationTokenSource? _accountCancellation;
    private Task? _loop;
    private bool _stopping;
    private IQQProtocol? _protocol;
    private AccountStateMachine _stateMachine = new();
    private TaskCompletionSource<Exception?>? _disconnected;
    private TaskCompletionSource<Exception?> _protocolReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AccountSupervisor(AccountConfiguration configuration, Func<AccountId, IQQProtocol> factory, BoundedStructuredLog log,
        HostMetrics metrics, Action<HostEvent> publish, Action<BotEvent>? publishAccountEvent = null)
    {
        _configuration = configuration;
        _factory = factory;
        _log = log;
        _metrics = metrics;
        _publish = publish;
        _publishAccountEvent = publishAccountEvent;
        Id = AccountId.Create(configuration.Id);
    }

    public AccountId Id { get; }
    public AccountState State => _stateMachine.State;
    public bool IsOnline => State == AccountState.Online;
    public string? LastError { get; private set; }
    public IQQProtocol? Protocol => _protocol;
    public int ReconnectAttempt { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken = default) => StartCoreAsync(cancellationToken);
    public Task ReconnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_loop is { IsCompleted: false })
        {
            Volatile.Read(ref _disconnected)?.TrySetResult(new ReconnectRequestedException());
            return Task.CompletedTask;
        }
        return StartCoreAsync(cancellationToken);
    }

    private async Task StartCoreAsync(CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_loop is { IsCompleted: false }) return;
            if (_stopping) throw new InvalidOperationException("Account is stopping.");
            // Core state machines have terminal states; a manual new lifecycle gets a fresh instance.
            if (State is AccountState.Stopped or AccountState.Faulted or AccountState.SessionExpired) _stateMachine = new AccountStateMachine();
            _protocolReady = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _disconnected = null;
            _accountCancellation?.Dispose();
            _accountCancellation = new CancellationTokenSource();
            _loop = RunAsync(_accountCancellation.Token);
            _stopping = false;
        }
        finally { _lifecycle.Release(); }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        CancellationTokenSource? pumpCancellation = null;
        Task? eventPump = null;
        Task? challengePump = null;
        try
        {
            Transition(AccountState.Connecting);
            _protocol = _factory(Id);
            if (_protocol.AccountId != Id) throw new InvalidOperationException("Protocol factory returned an instance for a different account.");
            pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            eventPump = PumpProtocolEventsAsync(_protocol.Events, pumpCancellation.Token);
            challengePump = PumpChallengesAsync(_protocol, pumpCancellation.Token);
            _metrics.AccountStart();
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _disconnected = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Transition(AccountState.Connecting);
                    await _protocol.StartAsync(ct);
                    _protocolReady.TrySetResult(null);
                    if (_protocol.State == AccountState.Online) Transition(AccountState.Online);
                    else Transition(AccountState.AwaitingLogin);
                    ReconnectAttempt = 0;
                    var disconnected = _disconnected;
                    await disconnected.Task.WaitAsync(ct);
                    throw await disconnected.Task ?? new InvalidOperationException("Protocol connection closed.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (ReconnectRequestedException) { continue; }
                catch (SessionExpiredException ex) { SetTerminal(ex, AccountState.SessionExpired, true); break; }
                catch (LoginFailedException ex) { SetTerminal(ex, AccountState.Faulted, true); break; }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException)
                {
                    SetTerminal(ex, AccountState.Faulted, true);
                    break;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    if (!await BackoffAsync(attempt: ReconnectAttempt + 1, ct)) break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Missing protocol registration is a configuration failure, never a successful start.
            LastError = ex.Message;
            _protocolReady.TrySetResult(ex);
            Transition(AccountState.Faulted);
            _log.Write("error", "account", "Account protocol is unavailable or unconfigured.", new Dictionary<string, string?> { ["account"] = Id.Value, ["error"] = ex.Message });
        }
        finally
        {
            pumpCancellation?.Cancel();
            await StopProtocolAsync();
            if (eventPump is not null && challengePump is not null) await Task.WhenAll(eventPump, challengePump);
            pumpCancellation?.Dispose();
            if (State is not (AccountState.Faulted or AccountState.SessionExpired))
            {
                Transition(AccountState.Stopping);
                Transition(AccountState.Stopped);
            }
            _metrics.AccountStop();
            _protocolReady.TrySetResult(new InvalidOperationException(LastError ?? "Protocol initialization did not complete."));
        }
    }

    private void SetTerminal(Exception ex, AccountState state, bool noAutomaticRetry)
    {
        LastError = ex.Message;
        if (ex is SessionExpiredException) _metrics.SessionExpiration(); else _metrics.LoginFailure();
        Transition(state);
        _log.Write(noAutomaticRetry ? "error" : "warn", "account", "Login/authentication requires user action; automatic retry stopped.", new Dictionary<string, string?> { ["account"] = Id.Value, ["error"] = ex.Message });
    }

    private async Task<bool> BackoffAsync(int attempt, CancellationToken ct)
    {
        if (!_configuration.AutoReconnect) return false;
        if (_configuration.Reconnect.MaxAttempts > 0 && attempt > _configuration.Reconnect.MaxAttempts)
        {
            LastError = "Reconnect attempts exhausted; automatic retry stopped.";
            Transition(AccountState.Faulted);
            _metrics.LoginFailure();
            _log.Write("error", "account", LastError, new Dictionary<string, string?> { ["account"] = Id.Value });
            return false;
        }
        ReconnectAttempt = attempt;
        if (State is AccountState.AwaitingLogin or AccountState.AwaitingScan or AccountState.AwaitingConfirmation or AccountState.LoggingIn)
            Transition(AccountState.Connecting);
        Transition(AccountState.Reconnecting);
        _metrics.Reconnect();
        var jitter = 1 + (Random.Shared.NextDouble() * 2 - 1) * _configuration.Reconnect.Jitter;
        var delay = Math.Min(_configuration.Reconnect.MaxDelayMs, _configuration.Reconnect.InitialDelayMs * Math.Pow(_configuration.Reconnect.Multiplier, attempt - 1));
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(delay * jitter, 100, _configuration.Reconnect.MaxDelayMs)), ct);
        return true;
    }

    public async Task<LoginChallenge> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        await _protocolReady.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        if (await _protocolReady.Task is { } initializationError) throw new InvalidOperationException("Protocol initialization failed.", initializationError);
        if (_disconnected?.Task.IsCompleted == true && await _disconnected.Task is { } disconnectError)
            throw new InvalidOperationException("Protocol disconnected during startup.", disconnectError);
        if (_protocol is null) throw new InvalidOperationException("Protocol is not configured for this account.");
        var challenge = await _protocol.BeginLoginAsync(cancellationToken);
        PublishChallenge(challenge);
        return challenge;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? loop;
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            _stopping = true;
            _accountCancellation?.Cancel();
            loop = _loop;
        }
        finally { _lifecycle.Release(); }
        if (loop is not null) await loop.WaitAsync(cancellationToken);
    }

    public async Task WaitUntilInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (await _protocolReady.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken) is { } error)
            throw new InvalidOperationException("Account protocol initialization failed.", error);
        if (_disconnected?.Task.IsCompleted == true && await _disconnected.Task is { } disconnectError)
            throw new InvalidOperationException("Account disconnected during startup.", disconnectError);
        if (State == AccountState.Faulted) throw new InvalidOperationException(LastError ?? "Account entered Faulted during startup.");
    }

    private async Task StopProtocolAsync()
    {
        if (_protocol is null) return;
        try { await _protocol.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (Exception ex) { _log.Write("warn", "account", "Protocol stop failed.", new Dictionary<string, string?> { ["account"] = Id.Value, ["error"] = ex.Message }); }
    }

    private async Task PumpProtocolEventsAsync(ChannelReader<BotEvent> events, CancellationToken ct)
    {
        try
        {
            await foreach (var botEvent in events.ReadAllAsync(ct))
            {
                try
                {
                    _publish(new BotEventHostEvent(botEvent));
                    _publishAccountEvent?.Invoke(botEvent);
                    if (botEvent is StateChangedBotEvent state)
                    {
                        if (state.Transition.Next is not (AccountState.Faulted or AccountState.Stopped or AccountState.Offline or AccountState.SessionExpired))
                            Transition(state.Transition.Next);
                        if (state.Transition.Next is AccountState.Faulted or AccountState.Stopped or AccountState.Offline or AccountState.SessionExpired)
                        {
                            Exception? failure = state.Transition.Next == AccountState.SessionExpired
                                ? new SessionExpiredException(Id, "Protocol reported that the saved session expired.")
                                : new InvalidOperationException($"Protocol reported {state.Transition.Next}.");
                            Volatile.Read(ref _disconnected)?.TrySetResult(failure);
                        }
                    }
                    if (botEvent is NoticeBotEvent { NoticeKind: BotNoticeKind.KickOffline })
                        Volatile.Read(ref _disconnected)?.TrySetResult(new SessionExpiredException(Id, "Account was kicked offline; a new QR login is required."));
                }
                catch (Exception ex) { _log.Write("error", "event", "Host event consumer failed.", new Dictionary<string, string?> { ["error"] = ex.Message }); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task PumpChallengesAsync(IQQProtocol protocol, CancellationToken ct)
    {
        try { await foreach (var challenge in protocol.ObserveLoginChallengesAsync(ct).WithCancellation(ct)) PublishChallenge(challenge); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _log.Write("error", "login", "Login challenge observation failed.", new Dictionary<string, string?> { ["account"] = Id.Value, ["error"] = ex.Message }); }
    }

    private void PublishChallenge(LoginChallenge challenge)
    {
        if (challenge.QrCodePng is { Length: > 4 * 1024 * 1024 }) throw new InvalidOperationException("Login QR image exceeds the management event limit.");
        var next = challenge.Stage switch
        {
            LoginStage.WaitingScan => AccountState.AwaitingScan,
            LoginStage.WaitingConfirm => AccountState.AwaitingConfirmation,
            LoginStage.LoggingIn => AccountState.LoggingIn,
            LoginStage.Online => AccountState.Online,
            LoginStage.Expired => AccountState.SessionExpired,
            _ => AccountState.Faulted
        };
        if (State is not (AccountState.Faulted or AccountState.SessionExpired)) Transition(next);
        if (challenge.Stage == LoginStage.Expired)
            Volatile.Read(ref _disconnected)?.TrySetResult(new SessionExpiredException(Id, "Login QR challenge expired."));
        else if (challenge.Stage == LoginStage.Failed)
            Volatile.Read(ref _disconnected)?.TrySetResult(new LoginFailedException(Id, challenge.Message ?? "Login challenge failed."));
        _publish(new LoginChallengeHostEvent(Id, challenge));
    }

    private void Transition(AccountState next)
    {
        if (!_stateMachine.TryTransition(next)) return;
        _publish(new AccountStateHostEvent(Id, next, LastError));
        _log.Write("info", "account", "Account state changed.", new Dictionary<string, string?> { ["account"] = Id.Value, ["state"] = next.ToString() });
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _accountCancellation?.Dispose();
        _lifecycle.Dispose();
    }

    private sealed class ReconnectRequestedException : Exception;
}
