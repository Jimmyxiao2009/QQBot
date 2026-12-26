using QQBot.Core.Identity;

namespace QQBot.Core.State;

public enum LoginStage { WaitingScan, WaitingConfirm, LoggingIn, Online, Expired, Failed }

/// <summary>Non-sensitive login observation delivered to supervisors and management UIs.</summary>
public sealed record LoginChallenge
{
    public required AccountId AccountId { get; init; }
    public required LoginStage Stage { get; init; }
    public byte[]? QrCodePng { get; init; }
    public SecretValue? QrToken { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public string? Message { get; init; }
}

/// <summary>Restored login state. All authentication material stays behind <see cref="SecretValue"/>.</summary>
public sealed class LoginSession
{
    public LoginSession(AccountId accountId, LoginStage stage, SecretValue? authToken = null, DateTimeOffset? expiresAt = null)
    {
        AccountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        if (!Enum.IsDefined(stage))
            throw new ArgumentOutOfRangeException(nameof(stage));
        Stage = stage;
        AuthToken = authToken;
        ExpiresAt = expiresAt;
    }

    public AccountId AccountId { get; }
    public LoginStage Stage { get; }
    public SecretValue? AuthToken { get; }
    public DateTimeOffset? ExpiresAt { get; }
    public bool IsOnline => Stage == LoginStage.Online;

    public override string ToString() => $"LoginSession(Account={AccountId}, Stage={Stage}, ExpiresAt={ExpiresAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, Credentials=[redacted])";
}

/// <summary>Non-sensitive persistence projection. Authentication material lives only in ISecureCredentialStore.</summary>
public sealed record LoginSessionMetadata(AccountId AccountId, LoginStage Stage, DateTimeOffset? ExpiresAt, string? CredentialKey);
