using Microsoft.Data.Sqlite;

namespace QQBot.Core.Storage;

/// <summary>
/// Persists stable positive OneBot Int64 message IDs for account-scoped QQ
/// protocol keys. SQLite AUTOINCREMENT preserves the high-water mark, including
/// after cleanup deletes the most recently allocated row.
/// </summary>
public sealed class MessageIdStore
{
    private const string KeyColumns = """
        account_id, chat_kind, peer_id, protocol_sequence, protocol_random,
        protocol_timestamp
        """;
    private const string KeyPredicates = """
        account_id = @account_id AND chat_kind = @chat_kind AND peer_id = @peer_id
        AND protocol_sequence = @protocol_sequence AND protocol_random = @protocol_random
        AND protocol_timestamp = @protocol_timestamp
        """;

    private readonly SqliteDatabase _database;
    private readonly MessageIdStoreOptions _options;

    public MessageIdStore(SqliteDatabase database, MessageIdStoreOptions? options = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _options = options ?? new MessageIdStoreOptions();
        _options.Validate();
    }

    public Task<long> GetOrCreateAsync(
        string accountId,
        string chatKind,
        string peerId,
        long protocolSequence,
        long protocolRandom,
        long protocolTimestamp,
        string senderId,
        CancellationToken cancellationToken)
        => GetOrCreateAsync(
            accountId,
            chatKind,
            peerId,
            protocolSequence,
            protocolRandom,
            protocolTimestamp,
            senderId,
            content: null,
            cancellationToken);

    public Task<long> GetOrCreateAsync(
        string accountId,
        string chatKind,
        string peerId,
        long protocolSequence,
        long protocolRandom,
        long protocolTimestamp,
        string senderId,
        string? content,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = new MessageIdKey(
            RequireIdentity(accountId, nameof(accountId)),
            RequireIdentity(chatKind, nameof(chatKind)),
            RequireIdentity(peerId, nameof(peerId)),
            protocolSequence,
            protocolRandom,
            protocolTimestamp);
        senderId = RequireIdentity(senderId, nameof(senderId));

        try
        {
            using var connection = _database.OpenConnection();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO message_ids (
                    message_id, {KeyColumns}, sender_id, content, created_at_unix_ms
                )
                VALUES (
                    NULL, @account_id, @chat_kind, @peer_id, @protocol_sequence,
                    @protocol_random, @protocol_timestamp, @sender_id, @content,
                    @created_at_unix_ms
                )
                ON CONFLICT ({KeyColumns}) DO NOTHING
                RETURNING message_id;
                """;
            AddKeyParameters(command, key);
            command.Parameters.AddWithValue("@sender_id", senderId);
            command.Parameters.AddWithValue("@content", (object?)BoundContent(content) ?? DBNull.Value);
            command.Parameters.AddWithValue("@created_at_unix_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            // The immediate transaction prevents cleanup from removing the selected
            // row between insertion and lookup. ON CONFLICT handles concurrent calls
            // and does not allocate a second OneBot ID for the same protocol key.
            var inserted = command.ExecuteScalar();
            long messageId;
            if (inserted is null or DBNull)
            {
                using var lookup = connection.CreateCommand();
                lookup.Transaction = transaction;
                lookup.CommandText = $"""
                    SELECT message_id FROM message_ids
                    WHERE {KeyPredicates};
                """;
                AddKeyParameters(lookup, key);
                var existing = lookup.ExecuteScalar();
                if (existing is null or DBNull)
                {
                    throw new InvalidOperationException(
                        "The message key disappeared while resolving its existing OneBot ID.");
                }

                messageId = Convert.ToInt64(existing);
            }
            else
            {
                messageId = Convert.ToInt64(inserted);
            }

            transaction.Commit();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(messageId);
        }
        catch (SqliteException ex)
        {
            throw _database.WrapException(ex);
        }
    }

    /// <summary>
    /// Resolves by globally unique OneBot ID. Transport handlers must use the
    /// account-scoped overload or compare the returned account before exposing data.
    /// </summary>
    public Task<MessageIdRecord?> TryResolveAsync(
        long messageId,
        CancellationToken cancellationToken = default)
        => TryResolveAsync(messageId, accountId: null, cancellationToken);

    /// <summary>Resolves an ID only when it belongs to <paramref name="accountId"/>.</summary>
    public async Task<MessageIdRecord?> TryResolveAsync(
        long messageId,
        string? accountId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (messageId <= 0)
        {
            return null;
        }

        accountId = accountId is null ? null : RequireIdentity(accountId, nameof(accountId));
        try
        {
            using var connection = _database.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT message_id, account_id, chat_kind, peer_id, protocol_sequence,
                       protocol_random, protocol_timestamp, sender_id, content,
                       created_at_unix_ms
                FROM message_ids
                WHERE message_id = @message_id
                  AND (@account_id IS NULL OR account_id = @account_id);
                """;
            command.Parameters.AddWithValue("@message_id", messageId);
            command.Parameters.AddWithValue("@account_id", (object?)accountId ?? DBNull.Value);

            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var key = new MessageIdKey(
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetInt64(6));
            var record = new MessageIdRecord(
                reader.GetInt64(0),
                key,
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetInt64(9));
            cancellationToken.ThrowIfCancellationRequested();
            return record;
        }
        catch (SqliteException ex)
        {
            throw _database.WrapException(ex);
        }
    }

    /// <summary>Runs the configured age and global row limits, returning deleted rows.</summary>
    public Task<int> CleanupAsync(CancellationToken cancellationToken = default)
        => CleanupAsync(_options.Retention, _options.MaxRecords, cancellationToken);

    /// <summary>
    /// Deletes rows older than <paramref name="olderThan"/> and/or rows beyond the
    /// newest <paramref name="maxRecords"/>. Deleted IDs are never reused.
    /// </summary>
    public async Task<int> CleanupAsync(
        TimeSpan? olderThan,
        int? maxRecords,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (olderThan is { } retention && retention <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(olderThan), "Retention must be positive.");
        }

        if (maxRecords is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRecords), "The row limit must be positive.");
        }

        try
        {
            using var connection = _database.OpenConnection();
            using var transaction = connection.BeginTransaction(deferred: false);
            var deleted = 0;
            if (olderThan is { } age)
            {
                var cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - age.TotalMilliseconds;
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM message_ids WHERE created_at_unix_ms < @cutoff;";
                command.Parameters.AddWithValue("@cutoff", (long)cutoff);
                deleted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (maxRecords is { } limit)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM message_ids
                    WHERE message_id NOT IN (
                        SELECT message_id FROM message_ids
                        ORDER BY message_id DESC
                        LIMIT @limit
                    );
                    """;
                command.Parameters.AddWithValue("@limit", limit);
                deleted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            transaction.Commit();
            cancellationToken.ThrowIfCancellationRequested();
            return deleted;
        }
        catch (SqliteException ex)
        {
            throw _database.WrapException(ex);
        }
    }

    private string? BoundContent(string? content)
    {
        if (!_options.StoreMessageContent || content is null)
        {
            return null;
        }

        var maximum = _options.MaxMessageContentLength;
        if (content.Length <= maximum)
        {
            return content;
        }

        var length = maximum;
        if (length > 0 && char.IsHighSurrogate(content[length - 1]) &&
            length < content.Length && char.IsLowSurrogate(content[length]))
        {
            length--;
        }

        return content[..length];
    }

    private static string RequireIdentity(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A non-empty identity value is required.", parameterName);
        }

        return value;
    }

    private static void AddKeyParameters(SqliteCommand command, MessageIdKey key)
    {
        command.Parameters.AddWithValue("@account_id", key.AccountId);
        command.Parameters.AddWithValue("@chat_kind", key.ChatKind);
        command.Parameters.AddWithValue("@peer_id", key.PeerId);
        command.Parameters.AddWithValue("@protocol_sequence", key.ProtocolSequence);
        command.Parameters.AddWithValue("@protocol_random", key.ProtocolRandom);
        command.Parameters.AddWithValue("@protocol_timestamp", key.ProtocolTimestamp);
    }
}
