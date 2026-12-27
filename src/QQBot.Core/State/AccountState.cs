namespace QQBot.Core.State;

public enum AccountState
{
    Created,
    Connecting,
    AwaitingLogin,
    AwaitingScan,
    AwaitingConfirmation,
    LoggingIn,
    Online,
    Reconnecting,
    SessionExpired,
    Offline,
    Stopping,
    Stopped,
    Faulted
}

public sealed record AccountStateTransition(AccountState Previous, AccountState Next, long Version);

/// <summary>Thread-safe state machine. Illegal and out-of-order transitions are rejected.</summary>
public sealed class AccountStateMachine
{
    private static readonly IReadOnlyDictionary<AccountState, AccountState[]> Allowed = new Dictionary<AccountState, AccountState[]>
    {
        [AccountState.Created] = [AccountState.Connecting, AccountState.Stopped],
        [AccountState.Connecting] = [AccountState.AwaitingLogin, AccountState.AwaitingScan, AccountState.AwaitingConfirmation, AccountState.LoggingIn, AccountState.Online, AccountState.Reconnecting, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.AwaitingLogin] = [AccountState.AwaitingScan, AccountState.AwaitingConfirmation, AccountState.Connecting, AccountState.Online, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.AwaitingScan] = [AccountState.AwaitingConfirmation, AccountState.Connecting, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.AwaitingConfirmation] = [AccountState.LoggingIn, AccountState.Connecting, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.LoggingIn] = [AccountState.Online, AccountState.Reconnecting, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.Online] = [AccountState.Reconnecting, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.Reconnecting] = [AccountState.Connecting, AccountState.AwaitingScan, AccountState.AwaitingConfirmation, AccountState.LoggingIn, AccountState.Online, AccountState.SessionExpired, AccountState.Offline, AccountState.Stopping, AccountState.Faulted],
        [AccountState.SessionExpired] = [AccountState.AwaitingScan, AccountState.Offline, AccountState.Stopping],
        [AccountState.Offline] = [AccountState.Connecting, AccountState.AwaitingScan, AccountState.Stopping],
        [AccountState.Stopping] = [AccountState.Stopped, AccountState.Offline, AccountState.SessionExpired, AccountState.Faulted],
        [AccountState.Stopped] = [],
        [AccountState.Faulted] = [AccountState.Connecting, AccountState.AwaitingScan, AccountState.Offline, AccountState.Stopping]
    };

    private int _state = (int)AccountState.Created;
    private long _version;
    private readonly object _sync = new();

    public AccountStateMachine(AccountState initialState = AccountState.Created)
    {
        if (!Enum.IsDefined(initialState))
            throw new ArgumentOutOfRangeException(nameof(initialState));
        _state = (int)initialState;
    }

    public AccountState State => (AccountState)Volatile.Read(ref _state);
    public long Version => Interlocked.Read(ref _version);

    /// <summary>Handlers run synchronously under the transition lock and must not reenter or block.</summary>
    public event EventHandler<AccountStateTransition>? StateChanged;

    /// <summary>Atomically performs a legal transition. Repeating the current state is an idempotent no-op.</summary>
    public bool TryTransition(AccountState next) => TryTransitionCore(next, null, out _);

    private bool TryTransitionCore(AccountState next, AccountState? expected, out AccountStateTransition transition)
    {
        transition = null!;
        lock (_sync)
        {
            if (!Enum.IsDefined(next))
                throw new ArgumentOutOfRangeException(nameof(next));
            var previous = (AccountState)Volatile.Read(ref _state);
            if (expected is { } expectedState && expectedState != previous)
                return false;
            if (previous == next)
            {
                transition = new AccountStateTransition(previous, next, Version);
                return true;
            }
            if (!Allowed.TryGetValue(previous, out var allowed) || !allowed.Contains(next))
                return false;
            Volatile.Write(ref _state, (int)next);
            var version = ++_version;
            transition = new AccountStateTransition(previous, next, version);
            StateChanged?.Invoke(this, transition);
            return true;
        }
    }

    /// <summary>Performs a compare-and-transition, useful when competing supervisors may race.</summary>
    public bool TryTransition(AccountState expected, AccountState next)
    {
        if (!Enum.IsDefined(expected))
            throw new ArgumentOutOfRangeException(nameof(expected));
        return TryTransitionCore(next, expected, out _);
    }

    public AccountStateTransition Transition(AccountState next)
    {
        if (!TryTransitionCore(next, null, out var transition))
            throw new InvalidOperationException($"Illegal account state transition from {State} to {next}.");
        return transition;
    }
}
