using System.Runtime.CompilerServices;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Core.Storage;
using QQBot.Core.Security;
using QQBot.Protocol.Login;
using QQBot.Protocol.Network;
using QQBot.Protocol.Services;

namespace QQBot.Protocol;

/// <summary>
/// Account-lifetime classic QQ protocol facade. Transport owns framing, heartbeats and request
/// matching; this type owns lifecycle projection, secure restore and the public event boundary.
/// </summary>
public sealed partial class QqProtocol : IQQProtocol, IAsyncDisposable
{
    private readonly AccountId _accountId;
    private readonly IQqCrypto _crypto;
    private readonly Func<ISsoTransport> _transportFactory;
    private readonly IAccountStore _accounts;
    private readonly ISecureCredentialStore _credentials;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly BoundedBotEventChannel _events = new(256, EventBackpressureMode.DropOldest);
    private readonly Channel<LoginChallenge> _challenges = Channel.CreateBounded<LoginChallenge>(16);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _sync = new();
    private ISsoTransport? _transport;
    private WtLoginClient? _login;
    private QrLoginSession? _qrSession;
    private ProtocolMessageService? _messages;
    private Task? _challengePump;
    private AccountProfile? _profile;
    private Exception? _terminalFailure;
    private bool _disposed;
    private int _disposeStarted;
    private int _loginGeneration;
    private bool _stopRequested;

    public QqProtocol(
        AccountId accountId,
        IQqCrypto crypto,
        Func<ISsoTransport> transportFactory,
        IAccountStore accounts,
        ISecureCredentialStore credentials,
        HttpClient? http = null,
        TimeProvider? timeProvider = null)
    {
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None
        })
        { Timeout = TimeSpan.FromSeconds(30) };
        _timeProvider = timeProvider ?? TimeProvider.System;
        StateMachine.StateChanged += OnStateChanged;
    }

    public AccountId AccountId => _accountId;
    public AccountState State => StateMachine.State;
    public ChannelReader<BotEvent> Events => _events.Reader;
    public AccountStateMachine StateMachine { get; } = new();

    public Task StartAsync(CancellationToken cancellationToken = default) => StartCoreAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken = default) => StopCoreAsync(cancellationToken);

    public async Task<LoginChallenge> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_stopRequested) throw new InvalidOperationException("The protocol account has been stopped.");
            if (State is AccountState.Online or AccountState.LoggingIn)
                throw new InvalidOperationException("The account is already logging in or online.");
            int generation = await PrepareAttemptAsync().ConfigureAwait(false);
            await DisposeTransportAsync().ConfigureAwait(false);
            var flow = await CreateLoginFlowAsync(cancellationToken).ConfigureAwait(false);
            if (_qrSession is not null) await _qrSession.DisposeAsync().ConfigureAwait(false);
            _qrSession = new QrLoginSession(_accountId, flow, _timeProvider);
            _challengePump = PumpChallengesAsync(_qrSession, generation, _lifetime.Token);
            Transition(AccountState.Connecting);
            Transition(AccountState.AwaitingScan);
            return await _qrSession.BeginLoginAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!_stopRequested) Fail(exception);
            await DisposeTransportAsync().ConfigureAwait(false);
            throw;
        }
        finally { _lifecycleGate.Release(); }
    }

    private async Task<int> PrepareAttemptAsync()
    {
        int generation = Interlocked.Increment(ref _loginGeneration);
        QrLoginSession? previous;
        lock (_sync) previous = _qrSession;
        if (previous is not null)
        {
            _qrSession = null;
            await previous.DisposeAsync().ConfigureAwait(false);
        }
        if (_challengePump is not null)
        {
            await _challengePump.ConfigureAwait(false);
            _challengePump = null;
        }
        lock (_sync)
        {
            _terminalFailure = null;
            _profile = null;
        }
        while (_challenges.Reader.TryRead(out _)) { }
        return generation;
    }

    public IAsyncEnumerable<LoginChallenge> ObserveLoginChallengesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        => _challenges.Reader.ReadAllAsync(cancellationToken);

    private void OnStateChanged(object? sender, AccountStateTransition transition)
    {
        if (transition.Previous == transition.Next) return;
        _events.TryWrite(StateChangedBotEvent.FromTransition(_accountId, transition, _timeProvider.GetUtcNow()));
    }

    private void Transition(AccountState next)
    {
        if (State == AccountState.Stopped) return;
        if (State == AccountState.SessionExpired && next == AccountState.Connecting)
        {
            StateMachine.TryTransition(AccountState.Offline);
        }
        if (!StateMachine.TryTransition(next))
            throw new InvalidOperationException($"Illegal account state transition from {State} to {next}.");
    }

    private void Fail(Exception exception)
    {
        lock (_sync)
        {
            if (_terminalFailure is null) _terminalFailure = exception;
        }
        if (State is not (AccountState.Stopped or AccountState.Stopping))
        {
            if (StateMachine.TryTransition(AccountState.Faulted)) return;
            if (StateMachine.TryTransition(AccountState.Offline)) return;
        }
    }

    private async Task PumpChallengesAsync(QrLoginSession session, int generation, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (LoginChallenge challenge in session.ObserveLoginChallengesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (generation != Volatile.Read(ref _loginGeneration)) return;
                LoginStage stage = challenge.Stage;
                if (stage is LoginStage.WaitingScan or LoginStage.WaitingConfirm or LoginStage.LoggingIn)
                {
                    AccountState next = stage switch
                    {
                        LoginStage.WaitingScan => AccountState.AwaitingScan,
                        LoginStage.WaitingConfirm => AccountState.AwaitingConfirmation,
                        _ => AccountState.LoggingIn
                    };
                    StateMachine.TryTransition(next);
                }
                else if (stage == LoginStage.Online)
                {
                    await CompleteLoginAsync(cancellationToken).ConfigureAwait(false);
                }
                else if (stage == LoginStage.Expired)
                {
                    var expired = new SessionExpiredException(_accountId, "QR challenge expired");
                    lock (_sync) _terminalFailure ??= expired;
                    if (StateMachine.TryTransition(AccountState.SessionExpired))
                        _events.TryWrite(new NoticeBotEvent(_accountId, "login:expired:" + StateMachine.Version,
                            BotNoticeKind.General, _timeProvider.GetUtcNow())
                        {
                            NoticeId = "qr-expired"
                        });
                }
                else if (stage == LoginStage.Failed)
                {
                    Fail(new LoginFailedException(_accountId, challenge.Message ?? "QR login failed"));
                }

                await _challenges.Writer.WriteAsync(challenge, cancellationToken).ConfigureAwait(false);
                _events.TryWrite(new LoginChallengeBotEvent(_accountId,
                    $"login:{_accountId}:{stage}:{StateMachine.Version}", challenge, _timeProvider.GetUtcNow()));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (generation == Volatile.Read(ref _loginGeneration) && !_stopRequested) Fail(exception);
        }
    }

    private async Task CompleteLoginAsync(CancellationToken cancellationToken)
    {
        WtLoginClient login = _login ?? throw new InvalidOperationException("Login client is unavailable.");
        _messages?.SetAuthenticatedUin(login.Uin);
        _profile = new AccountProfile(_accountId, login.Uin.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(login.Nickname) ? login.Uin.ToString(System.Globalization.CultureInfo.InvariantCulture) : login.Nickname)
        {
            Signature = "Watch QQ 9.0.1 classic protocol"
        };
        await _accounts.UpsertAsync(_profile, cancellationToken).ConfigureAwait(false);
        await new SecureTicketStore(_credentials, _accountId).SaveAsync(login.CreateTicketBundle(), cancellationToken).ConfigureAwait(false);
        if (StateMachine.TryTransition(AccountState.Online)) { }
        else if (State != AccountState.Online) Fail(new InvalidOperationException("Unable to project the online state."));
    }

    private async Task<ConnectedQrLoginFlow> CreateLoginFlowAsync(CancellationToken cancellationToken)
    {
        await _crypto.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        ISsoTransport transport = _transportFactory();
        _transport = transport;
        transport.PushReceived += OnPushReceived;
        transport.Disconnected += OnTransportDisconnected;
        var login = new WtLoginClient(_crypto, transport, _http, _timeProvider);
        _login = login;
        _messages = CreateMessageService(transport);
        await transport.ConnectAsync(cancellationToken).ConfigureAwait(false);
        return new ConnectedQrLoginFlow(login);
    }

    private async Task DisposeTransportAsync()
    {
        ISsoTransport? transport;
        lock (_sync) transport = _transport;
        if (transport is not null)
        {
            transport.PushReceived -= OnPushReceived;
            transport.Disconnected -= OnTransportDisconnected;
            transport.StopHeartbeat();
            await transport.DisposeAsync().ConfigureAwait(false);
        }
        ProtocolMessageService? messages;
        WtLoginClient? login;
        lock (_sync)
        {
            _transport = null;
            messages = _messages;
            _messages = null;
            login = _login;
            _login = null;
        }
        messages?.Dispose();
        login?.Dispose();
    }

    private void OnPushReceived(SsoReply reply)
    {
        _ = IngestPushAsync(reply.Command, reply.Body, reply.Compression == 1);
    }

    private async Task IngestPushAsync(string command, byte[] body, bool compressed)
    {
        try
        {
            if (_messages is not null)
                await _messages.IngestPushAsync(command, body, compressed, _lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception exception) { Fail(exception); }
    }

    private void OnTransportDisconnected(Exception exception)
    {
        if (_stopRequested || _disposed) return;
        if (exception is QqSessionExpiredException expired)
        {
            bool kicked = expired.Command == "MessageSvc.PushForceOffline";
            var failure = kicked
                ? new QqKickedOfflineException(_accountId, expired.Reason)
                : new SessionExpiredException(_accountId, expired.Reason);
            lock (_sync) _terminalFailure ??= failure;
            StateMachine.TryTransition(AccountState.SessionExpired);
            _ = DeleteExpiredTicketsAsync();
            _events.TryWrite(new NoticeBotEvent(_accountId, "session:expired:" + StateMachine.Version,
                kicked ? BotNoticeKind.KickOffline : BotNoticeKind.General, _timeProvider.GetUtcNow())
            {
                NoticeId = kicked ? "kick-offline" : "session-expired"
            });
            return;
        }

        bool kicked = exception is QqKickedOfflineException;
        if (kicked)
        {
            lock (_sync) _terminalFailure ??= new QqKickedOfflineException(_accountId, exception.Message);
            StateMachine.TryTransition(AccountState.SessionExpired);
            _events.TryWrite(new NoticeBotEvent(_accountId, "kick:offline:" + StateMachine.Version,
                BotNoticeKind.KickOffline, _timeProvider.GetUtcNow())
            { NoticeId = "kick-offline" });
            _ = DeleteExpiredTicketsAsync();
            return;
        }
        StateMachine.TryTransition(AccountState.Reconnecting);
        var terminal = kicked
            ? new QqKickedOfflineException(_accountId, exception.Message)
            : exception;
        lock (_sync) _terminalFailure ??= terminal;
        _events.TryWrite(new NoticeBotEvent(_accountId, "transport:disconnected:" + StateMachine.Version,
            kicked ? BotNoticeKind.KickOffline : BotNoticeKind.General, _timeProvider.GetUtcNow())
        {
            NoticeId = kicked ? "kick-offline" : "transport-disconnected"
        });
        StateMachine.TryTransition(AccountState.Faulted);
    }

    private async Task DeleteExpiredTicketsAsync()
    {
        try { await new SecureTicketStore(_credentials, _accountId).DeleteAsync(CancellationToken.None).ConfigureAwait(false); }
        catch { /* State/event already exposes the terminal condition; storage retry must not mask it. */ }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _stopRequested = true;
            _lifetime.Cancel();
            if (State is not (AccountState.Stopping or AccountState.Stopped)) StateMachine.TryTransition(AccountState.Stopping);
            try
            {
                if (_qrSession is not null)
                {
                    await _qrSession.DisposeAsync().ConfigureAwait(false);
                    _qrSession = null;
                }
                if (_challengePump is not null) await _challengePump.ConfigureAwait(false);
            }
            finally
            {
                try { await DisposeTransportAsync().ConfigureAwait(false); }
                finally
                {
                    StateMachine.TryTransition(AccountState.Stopped);
                    _challenges.Writer.TryComplete();
                    _events.TryComplete();
                }
            }
        }
        finally { _lifecycleGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposeStarted, 1, 0) != 0) return;
        try { await StopCoreAsync(CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            _disposed = true;
            StateMachine.StateChanged -= OnStateChanged;
            _lifecycleGate.Dispose();
            _lifetime.Dispose();
            if (_ownsHttp) _http.Dispose();
        }
    }
}

/// <summary>Terminal account exception raised when QQ explicitly kicks this session offline.</summary>
public sealed class QqKickedOfflineException : InvalidOperationException
{
    public QqKickedOfflineException(AccountId accountId, string? reason = null)
        : base($"QQ kicked account '{accountId}' offline{(string.IsNullOrWhiteSpace(reason) ? string.Empty : ": " + reason)}.")
        => AccountId = accountId;

    public AccountId AccountId { get; }
}

internal sealed class ConnectedQrLoginFlow(WtLoginClient login) : IQrLoginFlow
{
    public Task<byte[]> BeginAsync(CancellationToken cancellationToken) => login.BeginLoginAsync(cancellationToken);
    public SecretValue Token => login.QrToken;
    public Task<QrPollStatus> PollAsync(CancellationToken cancellationToken) => login.QueryQrStatusAsync(cancellationToken);
    public Task CompleteAsync(CancellationToken cancellationToken) => login.CompleteAsync(cancellationToken);
}
