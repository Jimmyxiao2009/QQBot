using System.Text.Json;
using Microsoft.Data.Sqlite;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Storage;
using QQBot.Core.State;
using QQBot.Host.Configuration;

namespace QQBot.Host.Storage;

/// <summary>Account metadata and login-session references. Authentication material is stored separately.</summary>
public sealed class SqliteAccountStore : IAccountStore, IDisposable
{
    private sealed record ProfileRecord(string Id, string Uin, string Nickname, string Signature, string? AvatarUrl);
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ISecureCredentialStore _credentials;
    private readonly string _directory;

    public SqliteAccountStore(string directory, ISecureCredentialStore credentials)
    {
        _directory = Path.GetFullPath(directory);
        _credentials = credentials;
        Directory.CreateDirectory(_directory);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_directory, "accounts.db"), Pooling = false }.ToString());
        _connection.Open();
        using var command = _connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;
            CREATE TABLE IF NOT EXISTS schema_version(version INTEGER PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS account_profiles(id TEXT PRIMARY KEY, json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS login_sessions(id TEXT PRIMARY KEY, stage INTEGER NOT NULL, credential_name TEXT, expires_utc TEXT);
            """;
        command.ExecuteNonQuery();
        command.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_version;";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version > 1) throw new InvalidOperationException("Account database schema is too new.");
        if (version == 0) { command.CommandText = "INSERT INTO schema_version VALUES(1);"; command.ExecuteNonQuery(); }
    }

    public async Task<AccountProfile?> FindAsync(AccountId accountId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var command = _connection.CreateCommand(); command.CommandText = "SELECT json FROM account_profiles WHERE id=$id;";
            command.Parameters.AddWithValue("$id", accountId.Value);
            var json = await command.ExecuteScalarAsync(cancellationToken) as string;
            return json is null ? null : FromRecord(JsonSerializer.Deserialize<ProfileRecord>(json)!);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var command = _connection.CreateCommand(); command.CommandText = "SELECT json FROM account_profiles ORDER BY id;";
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var profiles = new List<AccountProfile>();
            while (await reader.ReadAsync(cancellationToken)) profiles.Add(FromRecord(JsonSerializer.Deserialize<ProfileRecord>(reader.GetString(0))!));
            return profiles;
        }
        finally { _gate.Release(); }
    }

    public Task UpsertAsync(AccountProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var json = JsonSerializer.Serialize(new ProfileRecord(profile.AccountId.Value, profile.Uin, profile.Nickname, profile.Signature, profile.AvatarUrl));
        return ExecuteAsync("INSERT INTO account_profiles(id,json) VALUES($id,$json) ON CONFLICT(id) DO UPDATE SET json=excluded.json;", profile.AccountId.Value, json, cancellationToken);
    }

    public Task DeleteAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ExecuteAsync("DELETE FROM account_profiles WHERE id=$id; DELETE FROM login_sessions WHERE id=$id;", accountId.Value, "", cancellationToken);

    public async Task SetLoginSessionAsync(AccountId accountId, LoginSessionMetadata session, CancellationToken cancellationToken = default)
    {
        var credentialName = session.CredentialKey;
        await ExecuteAsync("""
            INSERT INTO login_sessions(id,stage,credential_name,expires_utc) VALUES($id,$stage,$credential,$expires)
            ON CONFLICT(id) DO UPDATE SET stage=excluded.stage,credential_name=excluded.credential_name,expires_utc=excluded.expires_utc;
            """, accountId.Value, "", ((int)session.Stage).ToString(), credentialName,
            session.ExpiresAt?.ToString("O") ?? "", cancellationToken);
    }

    public async Task<LoginSessionMetadata?> GetLoginSessionAsync(AccountId accountId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT stage,credential_name,expires_utc FROM login_sessions WHERE id=$id;";
            command.Parameters.AddWithValue("$id", accountId.Value);
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            var stage = (LoginStage)reader.GetInt32(0);
            var name = reader.IsDBNull(1) ? null : reader.GetString(1);
            var expiresText = reader.IsDBNull(2) ? null : reader.GetString(2);
            var expires = string.IsNullOrEmpty(expiresText) ? null : DateTimeOffset.Parse(expiresText, System.Globalization.CultureInfo.InvariantCulture);
            return new LoginSessionMetadata(accountId, stage, expires, name);
        }
        finally { _gate.Release(); }
    }

    private async Task ExecuteAsync(string sql, string id, string value, string? stage = null, string? credential = null, string? expires = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$json", value);
            command.Parameters.AddWithValue("$stage", stage is null ? 0 : int.Parse(stage, System.Globalization.CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$credential", credential ?? (object)DBNull.Value);
            command.Parameters.AddWithValue("$expires", expires ?? "");
            await command.ExecuteNonQueryAsync(ct); transaction.Commit();
        }
        finally { _gate.Release(); }
    }

    public string AccountDirectory(AccountId accountId) => Path.Combine(_directory, "accounts", accountId.Value);
    public string RootDirectory => _directory;
    private static AccountProfile FromRecord(ProfileRecord record) => new(AccountId.Create(record.Id), record.Uin, record.Nickname)
    {
        Signature = record.Signature, AvatarUrl = record.AvatarUrl
    };
    public void Dispose() { _connection.Dispose(); _gate.Dispose(); }
}
