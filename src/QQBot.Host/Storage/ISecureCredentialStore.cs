namespace QQBot.Host.Storage;

/// <summary>Write-only configuration secrets are persisted here, never in JSON configuration.</summary>
public interface ISecureCredentialStore
{
    Task SetAsync(string accountId, string name, byte[] value, CancellationToken cancellationToken = default);
    Task<byte[]?> GetAsync(string accountId, string name, CancellationToken cancellationToken = default);
    Task DeleteAsync(string accountId, string name, CancellationToken cancellationToken = default);
}

public sealed class SecureCredentialStoreException : Exception
{
    public SecureCredentialStoreException(string message, Exception? inner = null) : base(message, inner) { }
}
