using System.Threading.Channels;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Core.State;
using QQBot.Protocol.Network;

namespace QQBot.Protocol.Login;

public interface IQrLoginFlow
{
    Task<byte[]> BeginAsync(CancellationToken cancellationToken);
    SecretValue Token { get; }
    Task<QrPollStatus> PollAsync(CancellationToken cancellationToken);
    Task CompleteAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Platform-independent QR login challenge state machine. It owns polling/cancellation, emits
/// only non-sensitive challenges, and surfaces terminal expiry/failure as real exceptions.
/// </summary>
public sealed class QrLoginSession : IAsyncDisposable
{
    private static readonly TimeSpan DefaultChallengeLifetime = TimeSpan.FromMinutes(2);
    private readonly AccountId _accountId;
    private readonly IQrLoginFlow _flow;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _challengeLifetime;
    private readonly TimeSpan _pollInterval;
    private readonly SemaphoreSlim _beginGate = new(1, 1);
    private readonly Channel<LoginChallenge> _challenges = Channel.CreateBounded<LoginChallenge>(16);
    private readonly TaskCompletionSource<LoginChallenge> _terminal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _lifetime;
    private Task? _pollTask;
    private DateTimeOffset _expiresAt;
    private byte[]? _qrPng;
    private LoginStage _stage;
    private bool _begun;
    private bool _disposed;

    public QrLoginSession(
        AccountId accountId,
        IQrLoginFlow flow,
        TimeProvider? timeProvider = null,
        TimeSpan? challengeLifetime = null,
        TimeSpan? pollInterval = null)
    {
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        _flow = flow ?? throw new ArgumentNullException(nameof(flow));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _challengeLifetime = challengeLifetime ?? DefaultChallengeLifetime;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(2);
        if (_challengeLifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(challengeLifetime));
        if (_pollInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval));
    }

    public LoginStage Stage => _stage;
    public IAsyncEnumerable<LoginChallenge> ObserveLoginChallengesAsync(CancellationToken cancellationToken = default)
        => _challenges.Reader.ReadAllAsync(cancellationToken);

    public async Task<LoginChallenge> BeginLoginAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _beginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_begun)
                throw new InvalidOperationException("A QR login challenge has already been started.");
            _begun = true;
            byte[] png = await _flow.BeginAsync(cancellationToken).ConfigureAwait(false);
            if (png.Length == 0) throw new InvalidDataException("QR challenge contained no PNG data.");
            _qrPng = (byte[])png.Clone();
            _expiresAt = _timeProvider.GetUtcNow().Add(_challengeLifetime);
            _lifetime = new CancellationTokenSource();
            LoginChallenge challenge = CreateChallenge(LoginStage.WaitingScan);
            _stage = LoginStage.WaitingScan;
            await _challenges.Writer.WriteAsync(challenge, cancellationToken).ConfigureAwait(false);
            _pollTask = Task.Run(() => PollLoopAsync(_lifetime.Token));
            return challenge;
        }
        catch (Exception exception)
        {
            _stage = LoginStage.Failed;
            _terminal.TrySetException(new LoginFailedException(_accountId, SafeReason(exception)));
            _challenges.Writer.TryComplete();
            throw;
        }
        finally
        {
            _beginGate.Release();
        }
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
                if (_timeProvider.GetUtcNow() >= _expiresAt)
                {
                    _stage = LoginStage.Expired;
                    await PublishTerminalAsync(CreateChallenge(LoginStage.Expired, "二维码已过期"), cancellationToken).ConfigureAwait(false);
                    _terminal.TrySetException(new SessionExpiredException(_accountId, "QR challenge expired"));
                    _challenges.Writer.TryComplete();
                    return;
                }

                QrPollStatus status = await _flow.PollAsync(cancellationToken).ConfigureAwait(false);
                LoginStage next = MapPollStatus(status);
                if (next == LoginStage.Expired)
                {
                    _stage = LoginStage.Expired;
                    await PublishTerminalAsync(CreateChallenge(LoginStage.Expired, "二维码已过期"), cancellationToken).ConfigureAwait(false);
                    _terminal.TrySetException(new SessionExpiredException(_accountId, "QR challenge expired"));
                    _challenges.Writer.TryComplete();
                    return;
                }
                if (next == LoginStage.Failed)
                {
                    _stage = LoginStage.Failed;
                    await PublishTerminalAsync(CreateChallenge(LoginStage.Failed, "二维码登录已取消"), cancellationToken).ConfigureAwait(false);
                    _terminal.TrySetException(new LoginFailedException(_accountId, "QR challenge was cancelled"));
                    _challenges.Writer.TryComplete();
                    return;
                }
                if (next == LoginStage.WaitingScan)
                    continue;
                if (next == LoginStage.WaitingConfirm)
                {
                    if (Stage == LoginStage.WaitingScan)
                    {
                        _stage = LoginStage.WaitingConfirm;
                        await _challenges.Writer.WriteAsync(CreateChallenge(LoginStage.WaitingConfirm), cancellationToken).ConfigureAwait(false);
                    }
                    continue;
                }

                _stage = LoginStage.LoggingIn;
                await _challenges.Writer.WriteAsync(CreateChallenge(LoginStage.LoggingIn), cancellationToken).ConfigureAwait(false);
                await _flow.CompleteAsync(cancellationToken).ConfigureAwait(false);
                _stage = LoginStage.Online;
                LoginChallenge online = CreateChallenge(LoginStage.Online, "登录成功");
                await _challenges.Writer.WriteAsync(online, cancellationToken).ConfigureAwait(false);
                _terminal.TrySetResult(online);
                _challenges.Writer.TryComplete();
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _terminal.TrySetCanceled(cancellationToken);
            _challenges.Writer.TryComplete();
        }
        catch (Exception exception)
        {
            _stage = LoginStage.Failed;
            LoginChallenge failed = CreateChallenge(LoginStage.Failed, SafeReason(exception));
            _ = _challenges.Writer.TryWrite(failed);
            _terminal.TrySetException(new LoginFailedException(_accountId, SafeReason(exception)));
            _challenges.Writer.TryComplete();
        }
    }

    public Task<LoginChallenge> WaitForCompletionAsync(CancellationToken cancellationToken = default)
        => _terminal.Task.WaitAsync(cancellationToken);

    public static LoginStage MapPollStatus(QrPollStatus status) => status switch
    {
        QrPollStatus.WaitingScan => LoginStage.WaitingScan,
        QrPollStatus.WaitingConfirm => LoginStage.WaitingConfirm,
        QrPollStatus.Confirmed => LoginStage.LoggingIn,
        QrPollStatus.Expired => LoginStage.Expired,
        QrPollStatus.Cancelled => LoginStage.Failed,
        _ => LoginStage.Failed
    };

    private LoginChallenge CreateChallenge(LoginStage stage, string? message = null) => new()
    {
        AccountId = _accountId,
        Stage = stage,
        QrCodePng = stage is LoginStage.WaitingScan or LoginStage.WaitingConfirm ? _qrPng?.ToArray() : null,
        QrToken = stage is LoginStage.WaitingScan or LoginStage.WaitingConfirm ? _flow.Token : null,
        ExpiresAt = stage is LoginStage.WaitingScan or LoginStage.WaitingConfirm ? _expiresAt : null,
        Message = message
    };

    private Task PublishTerminalAsync(LoginChallenge challenge, CancellationToken cancellationToken)
        => _challenges.Writer.WriteAsync(challenge, cancellationToken).AsTask();

    private static string SafeReason(Exception exception)
        => exception switch
        {
            QqSessionExpiredException => "会话已失效，请重新扫码",
            SsoRejectedException => "QQ 拒绝了登录请求",
            OperationCanceledException => "登录已取消",
            _ => "登录失败（" + exception.GetType().Name + "）"
        };

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime?.Cancel();
        if (_pollTask is not null) await _pollTask.ConfigureAwait(false);
        _lifetime?.Dispose();
        _beginGate.Dispose();
        _challenges.Writer.TryComplete();
    }
}
