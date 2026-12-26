using QQBot.Core.Identity;

namespace QQBot.Core.Models;

/// <summary>Credential-free account configuration. Secret names are references, never secret values.</summary>
public sealed record AccountConfiguration(AccountId AccountId, string Uin, string DisplayName)
{
    public bool AutoConnect { get; init; } = true;
    public bool AutoReconnect { get; init; } = true;
    public string? CredentialKey { get; init; }
    public bool Enabled { get; init; } = true;
}
