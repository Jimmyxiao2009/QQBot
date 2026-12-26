using Microsoft.Data.Sqlite;

namespace QQBot.Core.Storage;

/// <summary>
/// Opens short-lived SQLite connections and performs versioned schema setup.
/// Connections are not shared between threads; WAL plus a busy timeout allows
/// concurrent readers and serializes short write transactions.
/// </summary>
public sealed class SqliteDatabase : IDisposable
{
    public const int CurrentSchemaVersion = 1;
    public const int DefaultBusyTimeoutMilliseconds = 30_000;

    private readonly string _connectionString;

    public SqliteDatabase(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A SQLite database path is required.", nameof(databasePath));
        }

        DatabasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            Pooling = false,
            DefaultTimeout = DefaultBusyTimeoutMilliseconds / 1000
        }.ToString();

        Initialize();
    }

    public string DatabasePath { get; }

    public SqliteConnection OpenConnection()
    {
        SqliteConnection? connection = null;
        try
        {
            connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandTimeout = DefaultBusyTimeoutMilliseconds / 1000;
            command.CommandText = $"PRAGMA busy_timeout = {DefaultBusyTimeoutMilliseconds};";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA foreign_keys = ON;";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA synchronous = NORMAL;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch (SqliteException ex)
        {
            connection?.Dispose();
            throw WrapException(ex);
        }
        catch
        {
            connection?.Dispose();
            throw;
        }
    }

    private void Initialize()
    {
        try
        {
            using var connection = OpenConnection();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA journal_mode = WAL;";
                var journalMode = Convert.ToString(command.ExecuteScalar());
                if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
                {
                    throw new MessageIdStoreDatabaseException(
                        DatabasePath,
                        $"journal_mode was expected to be WAL but was '{journalMode ?? "unknown"}'.",
                        new InvalidOperationException("SQLite did not enable WAL journal mode."));
                }
            }

            VerifyIntegrity(connection);

            using (var transaction = connection.BeginTransaction(TransactionMode.Immediate))
            {
                var version = Convert.ToInt32(Scalar(
                    connection,
                    transaction,
                    "PRAGMA user_version;"));
                if (version > CurrentSchemaVersion)
                {
                    throw new MessageIdStoreDatabaseException(
                        DatabasePath,
                        $"schema version {version} is newer than supported version {CurrentSchemaVersion}.",
                        new InvalidOperationException("Refusing to downgrade an unknown SQLite schema."));
                }

                if (version == 0)
                {
                    MigrateFromZero(connection, transaction);
                }
                else
                {
                    VerifyCurrentSchema(connection, transaction);
                }

                using var setVersion = connection.CreateCommand();
                setVersion.Transaction = transaction;
                setVersion.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
                setVersion.ExecuteNonQuery();
                transaction.Commit();
            }
        }
        catch (MessageIdStoreDatabaseException)
        {
            throw;
        }
        catch (SqliteException ex)
        {
            throw WrapException(ex);
        }
    }

    private static void MigrateFromZero(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS message_ids (
                message_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account_id TEXT NOT NULL,
                chat_kind TEXT NOT NULL,
                peer_id TEXT NOT NULL,
                protocol_sequence INTEGER NOT NULL,
                protocol_random INTEGER NOT NULL,
                protocol_timestamp INTEGER NOT NULL,
                sender_id TEXT NOT NULL,
                content TEXT,
                created_at_unix_ms INTEGER NOT NULL,
                UNIQUE (
                    account_id,
                    chat_kind,
                    peer_id,
                    protocol_sequence,
                    protocol_random,
                    protocol_timestamp
                )
            );
            """);

        Execute(connection, transaction, """
            CREATE INDEX IF NOT EXISTS ix_message_ids_protocol_lookup
            ON message_ids (
                account_id, chat_kind, peer_id, protocol_timestamp DESC, message_id DESC
            );
            """);

        Execute(connection, transaction, """
            CREATE INDEX IF NOT EXISTS ix_message_ids_account_time
            ON message_ids (account_id, protocol_timestamp DESC, message_id DESC);
            """);

        Execute(connection, transaction, """
            CREATE INDEX IF NOT EXISTS ix_message_ids_sender_time
            ON message_ids (account_id, sender_id, protocol_timestamp DESC, message_id DESC);
            """);

        Execute(connection, transaction, """
            CREATE INDEX IF NOT EXISTS ix_message_ids_created_at
            ON message_ids (created_at_unix_ms, message_id);
            """);
    }

    private static void VerifyCurrentSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        // A manually edited user_version must not make a missing/old schema look valid.
        Scalar(connection, transaction, """
            SELECT message_id, account_id, chat_kind, peer_id, protocol_sequence,
                   protocol_random, protocol_timestamp, sender_id, content, created_at_unix_ms
            FROM message_ids LIMIT 0;
            """);
    }

    private static void VerifyIntegrity(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        using var reader = command.ExecuteReader();
        var rows = 0;
        while (reader.Read())
        {
            rows++;
            var result = reader.GetString(0);
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new MessageIdStoreDatabaseException(
                    connection.DataSource,
                    $"integrity check failed: {result}",
                    new InvalidOperationException("SQLite quick_check reported database corruption."));
            }
        }

        if (rows == 0)
        {
            throw new MessageIdStoreDatabaseException(
                connection.DataSource,
                "integrity check returned no result.",
                new InvalidOperationException("SQLite quick_check did not produce a status."));
        }
    }

    private static object? Scalar(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string commandText)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        return command.ExecuteScalar();
    }

    private static void Execute(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string commandText)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        command.ExecuteNonQuery();
    }

    internal MessageIdStoreDatabaseException WrapException(SqliteException exception)
    {
        var detail = exception.SqliteErrorCode == 11
            ? "SQLite reported database corruption."
            : exception.SqliteErrorCode is 8 or 14
                ? "SQLite could not read or write the database file."
                : "SQLite rejected the database operation.";
        return new MessageIdStoreDatabaseException(DatabasePath, detail, exception);
    }

    public void Dispose()
    {
        // All connections are owned by individual operations and disposed there.
    }
}
