using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.State;

namespace QQBot.Core.Storage;

/// <summary>Account metadata persistence. Secrets are accepted only through a secure-store reference.</summary>
public interface IAccountStore
{
    Task<AccountProfile?> FindAsync(AccountId accountId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default);
    Task UpsertAsync(AccountProfile profile, CancellationToken cancellationToken = default);
    Task DeleteAsync(AccountId accountId, CancellationToken cancellationToken = default);
    Task SetLoginSessionAsync(AccountId accountId, LoginSessionMetadata session, CancellationToken cancellationToken = default);
    Task<LoginSessionMetadata?> GetLoginSessionAsync(AccountId accountId, CancellationToken cancellationToken = default);
}
