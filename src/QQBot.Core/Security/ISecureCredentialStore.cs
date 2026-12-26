using QQBot.Core.Identity;

namespace QQBot.Core.Security;

/// <summary>OS-backed credential storage. JSON configuration must never contain these values.</summary>
public interface ISecureCredentialStore
{
    Task<string?> GetAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default);
    Task SetAsync(AccountId accountId, string credentialName, string value, CancellationToken cancellationToken = default);
    Task DeleteAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default);
}
