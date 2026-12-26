using QQBot.Core.Identity;
using QQBot.Core.Models;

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

/// <summary>
/// PbSendMsg was acknowledged, but no matching identity echo arrived before the bounded wait.
/// The message may have been sent. Callers must reconcile and must never automatically resend it
/// or expose <see cref="ProvisionalReceipt"/> as a confirmed OneBot message_id.
/// </summary>
public sealed class ProtocolMessageSendOutcomeUnknownException : InvalidOperationException
{
    public ProtocolMessageSendOutcomeUnknownException(MessageReceipt provisionalReceipt, Exception? inner = null)
        : base("QQ accepted PbSendMsg, but no matching realtime echo arrived. The send outcome is unknown; do not automatically resend and do not treat the provisional receipt as a confirmed message_id.", inner)
    {
        ProvisionalReceipt = provisionalReceipt ?? throw new ArgumentNullException(nameof(provisionalReceipt));
    }

    public MessageReceipt ProvisionalReceipt { get; }
    public AccountId AccountId => ProvisionalReceipt.AccountId;
    public ChatId ChatId => ProvisionalReceipt.ChatId;
}
