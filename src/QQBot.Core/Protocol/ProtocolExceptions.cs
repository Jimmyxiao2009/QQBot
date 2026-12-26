using QQBot.Core.Identity;

namespace QQBot.Core.Protocol;

/// <summary>The account's saved login was rejected or expired and needs a fresh challenge.</summary>
public sealed class SessionExpiredException : InvalidOperationException
{
    public SessionExpiredException(AccountId accountId, string? reason = null)
        : base($"Login session expired for account '{accountId}'{(reason is null ? string.Empty : ": " + reason)}.")
        => AccountId = accountId;

    public AccountId AccountId { get; }
}

/// <summary>A login challenge failed without being swallowed or converted to success.</summary>
public sealed class LoginFailedException : InvalidOperationException
{
    public LoginFailedException(AccountId accountId, string reason)
        : base($"Login failed for account '{accountId}': {reason ?? "unspecified failure"}")
    {
        AccountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        Reason = reason ?? throw new ArgumentNullException(nameof(reason));
    }

    public AccountId AccountId { get; }
    public string Reason { get; }
}
