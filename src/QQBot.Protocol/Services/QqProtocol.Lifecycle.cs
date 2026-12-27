using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Protocol.Login;
using QQBot.Protocol.Network;
using QQBot.Protocol.Services;

namespace QQBot.Protocol;

public sealed partial class QqProtocol
{
    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_stopRequested) throw new InvalidOperationException("A stopped protocol instance cannot be restarted.");
            if (State is AccountState.Online or AccountState.Connecting or AccountState.LoggingIn)
                return;
            await PrepareAttemptAsync().ConfigureAwait(false);
            if (_transport is not null) await DisposeTransportAsync().ConfigureAwait(false);
            await _crypto.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            Transition(AccountState.Connecting);
            ISsoTransport transport = _transportFactory();
            _transport = transport;
            transport.PushReceived += OnPushReceived;
            transport.Disconnected += OnTransportDisconnected;
            var login = new WtLoginClient(_crypto, transport, _http, _timeProvider);
            _login = login;
            SecureTicketStore store = new(_credentials, _accountId);
            TicketBundle? tickets;
            try { tickets = await store.LoadAsync(cancellationToken).ConfigureAwait(false); }
            catch (InvalidDataException)
            {
                await store.DeleteAsync(CancellationToken.None).ConfigureAwait(false);
                throw new SessionExpiredException(_accountId, "Stored login credentials are invalid; scan again.");
            }

            if (tickets is null)
            {
                AccountProfile? profile = await _accounts.FindAsync(_accountId, cancellationToken).ConfigureAwait(false);
                _profile = profile;
                StateMachine.TryTransition(AccountState.AwaitingLogin);
                return;
            }

            _messages = CreateMessageService(transport);
            login.RestoreSession(tickets);
            _messages.SetAuthenticatedUin(login.Uin);
            await transport.ConnectAsync(cancellationToken).ConfigureAwait(false);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                try { await login.RegisterOnlineAsync(timeout.Token).ConfigureAwait(false); }
                catch (SsoRejectedException) when (login.CanRefreshTickets)
                {
                    if (!transport.IsConnected) await transport.ConnectAsync(timeout.Token).ConfigureAwait(false);
                    await login.RefreshTicketsAsync(timeout.Token).ConfigureAwait(false);
                    await login.RegisterOnlineAsync(timeout.Token).ConfigureAwait(false);
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
            ThrowIfTerminal();
            if (!transport.IsConnected) throw new IOException("QQ disconnected while validating the restored session.");

            _profile = new AccountProfile(_accountId, login.Uin.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(login.Nickname) ? login.Uin.ToString(System.Globalization.CultureInfo.InvariantCulture) : login.Nickname)
            {
                Signature = "Watch QQ 9.0.1 classic protocol"
            };
            await _accounts.UpsertAsync(_profile, cancellationToken).ConfigureAwait(false);
            await store.SaveAsync(login.CreateTicketBundle(), cancellationToken).ConfigureAwait(false);
            if (!StateMachine.TryTransition(AccountState.Online)) Fail(new InvalidOperationException("Unable to project restored login online."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_sync)
            {
                if (!_stopRequested && _terminalFailure is null) StateMachine.TryTransition(AccountState.Offline);
            }
            throw;
        }
        catch (Exception exception)
        {
            Exception projected = ProjectFailure(exception);
            if (projected is SessionExpiredException or QqKickedOfflineException)
            {
                var store = new SecureTicketStore(_credentials, _accountId);
                try { await store.DeleteAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                lock (_sync) _terminalFailure = projected;
                StateMachine.TryTransition(AccountState.SessionExpired);
            }
            else Fail(projected);
            await DisposeTransportAsync().ConfigureAwait(false);
            throw projected;
        }
        finally { _lifecycleGate.Release(); }
    }

    private Exception ProjectFailure(Exception exception) => exception switch
    {
        QqSessionExpiredException expired => expired.Command == "MessageSvc.PushForceOffline"
            ? new QqKickedOfflineException(_accountId, expired.Reason)
            : new SessionExpiredException(_accountId, expired.Reason),
        QqKickedOfflineException kicked => kicked,
        // Only authentication commands invalidate saved tickets. Registration/rate-limit failures
        // remain retryable transport errors and must not destroy a potentially valid session.
        SsoRejectedException rejected when rejected.Command is "wtlogin.login" or "wtlogin.exchange_emp"
            => new SessionExpiredException(_accountId,
                "QQ rejected the saved authentication. " + rejected.Command + " (" + rejected.Code + ")."),
        _ => exception
    };

    private void ThrowIfTerminal()
    {
        lock (_sync)
        {
            if (_terminalFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_terminalFailure).Throw();
        }
    }

    private void EnsureOnline()
    {
        ThrowIfTerminal();
        if (State != AccountState.Online || _transport is not { IsConnected: true })
            throw new InvalidOperationException($"The QQ account is not online (state: {State}).");
    }

    public Task<AccountProfile> GetAccountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        return Task.FromResult(_profile ?? throw new InvalidOperationException("Account profile has not been loaded."));
    }

    private ProtocolMessageService CreateMessageService(ISsoTransport transport)
    {
        return new ProtocolMessageService(transport, _crypto, _accountId,
            message => PublishMessageAsync(message, _lifetime.Token), _timeProvider);
    }
}
