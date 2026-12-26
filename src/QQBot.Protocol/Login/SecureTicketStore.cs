using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using QQBot.Core.Identity;
using QQBot.Core.Security;

namespace QQBot.Protocol.Login;

/// <summary>
/// Versioned, OS-backed ticket persistence. Values are encoded only for the string-based
/// ISecureCredentialStore boundary and are never written to logs or configuration files.
/// </summary>
public sealed class SecureTicketStore
{
    public const string CredentialName = "qqbot.classic.tickets.v1";
    private const int MaximumEncodedCharacters = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ISecureCredentialStore _credentials;
    private readonly AccountId _accountId;

    public SecureTicketStore(ISecureCredentialStore credentials, AccountId accountId)
    {
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
    }

    public async Task<TicketBundle?> LoadAsync(CancellationToken cancellationToken = default)
    {
        string? encoded = await _credentials.GetAsync(_accountId, CredentialName, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(encoded)) return null;
        if (encoded.Length > MaximumEncodedCharacters)
            throw new InvalidDataException("Stored ticket bundle exceeds the supported size.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException) { throw new InvalidDataException("Stored ticket bundle is not valid Base64."); }
        try
        {
            TicketBundle? bundle = JsonSerializer.Deserialize<TicketBundle>(bytes, JsonOptions);
            if (bundle is null || bundle.Version != 1 || bundle.Uin == 0)
                throw new InvalidDataException("Stored ticket bundle has an unsupported version or identity.");
            TicketBundleValidator.Validate(bundle);
            return bundle;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task SaveAsync(TicketBundle bundle, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.Version != 1 || bundle.Uin == 0)
            throw new InvalidDataException("Cannot persist an incomplete ticket bundle.");
        TicketBundleValidator.Validate(bundle);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(bundle, JsonOptions);
        try
        {
            string encoded = Convert.ToBase64String(bytes);
            if (encoded.Length > MaximumEncodedCharacters)
                throw new InvalidDataException("Ticket bundle exceeds the supported size.");
            await _credentials.SetAsync(_accountId, CredentialName, encoded, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
        => _credentials.DeleteAsync(_accountId, CredentialName, cancellationToken);
}

public sealed record TicketBundle
{
    public int Version { get; init; } = 1;
    public required ulong Uin { get; init; }
    public string Nickname { get; init; } = string.Empty;
    public required byte[] WtKey { get; init; }
    public required byte[] Tgt { get; init; }
    public required byte[] D2 { get; init; }
    public required byte[] D2Key { get; init; }
    public required byte[] Ksid { get; init; }
    public required byte[] SessionId { get; init; }
    public required byte[] Skey { get; init; }
    public required Dictionary<string, string> Pskeys { get; init; }
    public required byte[] EncryptedA1 { get; init; }
    public required byte[] A1Key { get; init; }
    public required byte[] TgtKey { get; init; }
    public required byte[] NoPicSig { get; init; }
    public DateTimeOffset TicketUpdatedUtc { get; init; }

    public override string ToString() => $"TicketBundle(Uin=[redacted], Version={Version}, Pskeys={Pskeys?.Count ?? 0})";
}

internal static class TicketBundleValidator
{
    public static void Validate(TicketBundle bundle)
    {
        byte[][] arrays = [bundle.WtKey, bundle.Tgt, bundle.D2, bundle.D2Key, bundle.Ksid,
            bundle.SessionId, bundle.Skey, bundle.EncryptedA1, bundle.A1Key, bundle.TgtKey, bundle.NoPicSig];
        if (arrays.Any(static value => value is null))
            throw new InvalidDataException("Stored ticket bundle is missing byte fields.");
        if (bundle.D2Key.Length != 16 || bundle.A1Key.Length != 16 || bundle.TgtKey.Length != 16 ||
            (bundle.SessionId.Length != 0 && bundle.SessionId.Length != 4))
            throw new InvalidDataException("Stored ticket bundle contains invalid key/session lengths.");
        if (bundle.Pskeys is null)
            throw new InvalidDataException("Stored ticket bundle is missing pskey fields.");
    }
}
