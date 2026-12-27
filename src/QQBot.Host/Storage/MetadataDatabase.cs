using Microsoft.Data.Sqlite;

namespace QQBot.Host.Storage;

/// <summary>Small WAL database for host metadata only. Message bodies require explicit opt-in.</summary>
public sealed class MetadataDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MetadataDatabase(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString());
        _connection.Open();
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON; PRAGMA synchronous=NORMAL;";
        command.ExecuteNonQuery();
        Migrate();
    }

    public int SchemaVersion { get; private set; }

    private void Migrate()
    {
        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_version(version INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS accounts(
              id TEXT PRIMARY KEY, display_name TEXT NOT NULL, enabled INTEGER NOT NULL,
              created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS connections(
              id TEXT PRIMARY KEY, account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
              kind TEXT NOT NULL, config_json TEXT NOT NULL, enabled INTEGER NOT NULL,
              updated_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS host_metadata(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
        command.CommandText = "SELECT COALESCE(MAX(version),0) FROM schema_version;";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version > 1) throw new InvalidOperationException($"Database schema version {version} is newer than supported version 1.");
        if (version == 0)
        {
            command.CommandText = "INSERT INTO schema_version(version) VALUES(1);";
            command.ExecuteNonQuery();
        }
        SchemaVersion = 1;
        transaction.Commit();
    }

    public async Task SaveAccountAsync(string id, string displayName, bool enabled, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO accounts(id,display_name,enabled,created_utc,updated_utc) VALUES($id,$name,$enabled,$now,$now)
                ON CONFLICT(id) DO UPDATE SET display_name=excluded.display_name,enabled=excluded.enabled,updated_utc=excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$name", displayName);
            command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0); command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public async Task SaveConnectionAsync(string id, string accountId, string kind, string configJson, bool enabled, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO connections(id,account_id,kind,config_json,enabled,updated_utc) VALUES($id,$account,$kind,$json,$enabled,$now)
                ON CONFLICT(id) DO UPDATE SET account_id=excluded.account_id,kind=excluded.kind,config_json=excluded.config_json,enabled=excluded.enabled,updated_utc=excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$account", accountId); command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$json", configJson); command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public void Dispose() { _connection.Dispose(); _gate.Dispose(); }
}
