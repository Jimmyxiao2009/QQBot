using Microsoft.Data.Sqlite;
using Xunit;

namespace QQBot.Core.Tests.Storage;

internal sealed class TemporarySqliteDatabase : IDisposable
{
    private readonly string _directory;

    public TemporarySqliteDatabase()
    {
        _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "QQBot.MessageIdTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        Path = System.IO.Path.Combine(_directory, "messages.sqlite");
    }

    public string Path { get; }

    public SqliteConnection OpenRawConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout = 30000;";
        command.ExecuteNonQuery();
        return connection;
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}

public sealed class MessageIdStoreTests
{
    [Fact]
    public async Task DuplicateOutOfOrderAndReopenedKeysKeepTheirOriginalIds()
    {
        using var files = new TemporarySqliteDatabase();
        long first;
        long outOfOrder;
        await using (var store = new SqliteDatabase(files.Path))
        {
            var messages = new MessageIdStore(store);
            first = await messages.GetOrCreateAsync("qq-100", "group", "200", 100, 7, 1_700_000_000, "300", CancellationToken.None);
            outOfOrder = await messages.GetOrCreateAsync("qq-100", "group", "200", 99, 7, 1_700_000_001, "300", CancellationToken.None);
            Assert.True(first > 0);
            Assert.True(outOfOrder > first);
        }

        await using (var store = new SqliteDatabase(files.Path))
        {
            var messages = new MessageIdStore(store);
            Assert.Equal(first, await messages.GetOrCreateAsync("qq-100", "group", "200", 100, 7, 1_700_000_000, "999", CancellationToken.None));
            Assert.Equal(outOfOrder, await messages.GetOrCreateAsync("qq-100", "group", "200", 99, 7, 1_700_000_001, "300", CancellationToken.None));
            var resolved = await messages.TryResolveAsync(first, CancellationToken.None);
            Assert.NotNull(resolved);
            Assert.Equal("qq-100", resolved.Key.AccountId);
            Assert.Equal("300", resolved.SenderId);
        }
    }

    [Fact]
    public async Task ConcurrentDuplicateCallsAllocateExactlyOneId()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database);

        var ids = await Task.WhenAll(Enumerable.Range(0, 48).Select(index => Task.Run(async () =>
        {
            var concurrentStore = new MessageIdStore(database);
            return await concurrentStore.GetOrCreateAsync("qq-100", "private", "200", 100, index % 4, 1_700_000_000, "300", CancellationToken.None);
        })));

        Assert.All(ids, id => Assert.Equal(ids[0], id));
        Assert.Equal(ids[0], await store.GetOrCreateAsync("qq-100", "private", "200", 100, 0, 1_700_000_000, "300", CancellationToken.None));
    }

    [Fact]
    public async Task ConcurrentDistinctKeysReceiveUniquePositiveIds()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database);

        var ids = await Task.WhenAll(Enumerable.Range(0, 64).Select(index => Task.Run(async () =>
            await store.GetOrCreateAsync("qq-100", "group", "200", index, 0, 1_700_000_000, "300", CancellationToken.None))));

        Assert.All(ids, id => Assert.True(id > 0));
        Assert.All(ids.GroupBy(id => id), group => Assert.Single(group));
    }

    [Fact]
    public async Task SamePeerOnTwoAccountsNeverResolvesAcrossAccounts()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database);

        var firstAccountId = await store.GetOrCreateAsync("qq-100", "group", "200", 10, 20, 30, "300", CancellationToken.None);
        var secondAccountId = await store.GetOrCreateAsync("qq-101", "group", "200", 10, 20, 30, "300", CancellationToken.None);

        Assert.NotEqual(firstAccountId, secondAccountId);
        Assert.Equal("qq-100", (await store.TryResolveAsync(firstAccountId, "qq-100"))!.Key.AccountId);
        Assert.Equal("qq-101", (await store.TryResolveAsync(secondAccountId, "qq-101"))!.Key.AccountId);
        Assert.Null(await store.TryResolveAsync(firstAccountId, "qq-101"));
        Assert.Null(await store.TryResolveAsync(secondAccountId, "qq-100"));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(999_999L)]
    public async Task UnknownOrNonPositiveIdsResolveToNull(long messageId)
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database);

        Assert.Null(await store.TryResolveAsync(messageId, CancellationToken.None));
    }

    [Fact]
    public async Task ExistingVersionZeroDatabaseMigratesWithoutDeletingLegacyData()
    {
        using var files = new TemporarySqliteDatabase();
        using (var connection = files.OpenRawConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE legacy_notes (note TEXT NOT NULL);
                INSERT INTO legacy_notes (note) VALUES ('keep me');
                PRAGMA user_version = 0;
                """;
            command.ExecuteNonQuery();
        }

        await using (var database = new SqliteDatabase(files.Path))
        {
            Assert.Equal(SqliteDatabase.CurrentSchemaVersion, ReadUserVersion(database));
        }

        await using var reopened = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(reopened);
        Assert.True(await store.GetOrCreateAsync("qq-100", "private", "200", 1, 2, 3, "300", CancellationToken.None) > 0);
        Assert.Equal(SqliteDatabase.CurrentSchemaVersion, ReadUserVersion(reopened));
        using var checkLegacy = reopened.OpenConnection();
        using var legacyCommand = checkLegacy.CreateCommand();
        legacyCommand.CommandText = "SELECT note FROM legacy_notes;";
        Assert.Equal("keep me", legacyCommand.ExecuteScalar());
    }

    [Fact]
    public async Task InitializedDatabaseUsesWalBusyTimeoutAndRequiredIndexes()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", command.ExecuteScalar());
        command.CommandText = "PRAGMA busy_timeout;";
        Assert.Equal(30_000L, command.ExecuteScalar());
        command.CommandText = "PRAGMA index_list(message_ids);";
        var indexes = new HashSet<string>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                indexes.Add(reader.GetString(1));
            }
        }

        Assert.Contains("ix_message_ids_protocol_lookup", indexes);
        Assert.Contains("ix_message_ids_account_time", indexes);
        Assert.Contains("ix_message_ids_sender_time", indexes);
        Assert.Contains("ix_message_ids_created_at", indexes);
    }

    [Fact]
    public void NewerSchemaIsRejectedWithoutModifyingItsVersion()
    {
        using var files = new TemporarySqliteDatabase();
        using (var connection = files.OpenRawConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version = 99;";
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<MessageIdStoreDatabaseException>(() => new SqliteDatabase(files.Path));
        Assert.Contains("newer than supported", error.Message);
        using var check = files.OpenRawConnection();
        using var checkCommand = check.CreateCommand();
        checkCommand.CommandText = "PRAGMA user_version;";
        Assert.Equal(99L, checkCommand.ExecuteScalar());
    }

    [Fact]
    public void CorruptDatabaseThrowsActionableErrorAndIsNotDeleted()
    {
        using var files = new TemporarySqliteDatabase();
        const string original = "this is not a sqlite database; preserve it for diagnosis";
        File.WriteAllText(files.Path, original);

        var error = Assert.Throws<MessageIdStoreDatabaseException>(() => new SqliteDatabase(files.Path));

        Assert.Contains("not deleted", error.Message);
        Assert.Equal(files.Path, error.DatabasePath);
        Assert.IsType<SqliteException>(error.InnerException);
        Assert.Equal(original, File.ReadAllText(files.Path));
    }

    [Fact]
    public async Task ConfiguredCleanupAppliesGlobalLimitWithoutIdReuse()
    {
        using var files = new TemporarySqliteDatabase();
        long next;
        await using (var database = new SqliteDatabase(files.Path))
        {
            var store = new MessageIdStore(database, new MessageIdStoreOptions
            {
                Retention = null,
                MaxRecords = 2
            });
            var ids = new List<long>();
            for (var index = 0; index < 4; index++)
            {
                ids.Add(await store.GetOrCreateAsync("qq-100", "group", "200", index, 0, 1_700_000_000, "300", CancellationToken.None));
            }

            Assert.Equal(2, await store.CleanupAsync());
            Assert.Null(await store.TryResolveAsync(ids[0]));
            Assert.Null(await store.TryResolveAsync(ids[1]));
            Assert.NotNull(await store.TryResolveAsync(ids[2]));
            Assert.NotNull(await store.TryResolveAsync(ids[3]));

            using var connection = database.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM message_ids;";
            Assert.Equal(2, command.ExecuteNonQuery());

            next = await store.GetOrCreateAsync("qq-100", "group", "200", 99, 0, 1_700_000_000, "300", CancellationToken.None);
            Assert.True(next > ids[3]);
            Assert.NotNull(await store.TryResolveAsync(next));
        }

        await using var reopened = new SqliteDatabase(files.Path);
        var reopenedStore = new MessageIdStore(reopened);
        Assert.Equal(0, await reopenedStore.CleanupAsync(TimeSpan.FromDays(1), maxRecords: null));
        var afterReopen = await reopenedStore.GetOrCreateAsync("qq-100", "group", "200", 100, 0, 1_700_000_000, "300", CancellationToken.None);
        Assert.True(afterReopen > next);
    }

    [Fact]
    public async Task RetentionCleanupDeletesOnlyExpiredMappings()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database, new MessageIdStoreOptions
        {
            Retention = TimeSpan.FromDays(7),
            MaxRecords = null
        });
        var expired = await store.GetOrCreateAsync("qq-100", "group", "200", 1, 0, 1, "300", CancellationToken.None);
        var fresh = await store.GetOrCreateAsync("qq-100", "group", "200", 2, 0, 2, "300", CancellationToken.None);

        using (var connection = database.OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE message_ids SET created_at_unix_ms = @old WHERE message_id = @id;";
            command.Parameters.AddWithValue("@old", DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("@id", expired);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        Assert.Equal(1, await store.CleanupAsync());
        Assert.Null(await store.TryResolveAsync(expired));
        Assert.NotNull(await store.TryResolveAsync(fresh));
    }

    [Fact]
    public async Task MessageContentIsOptInAndBounded()
    {
        using var files = new TemporarySqliteDatabase();
        await using (var database = new SqliteDatabase(files.Path))
        {
            var store = new MessageIdStore(database);
            var id = await store.GetOrCreateAsync("qq-100", "private", "200", 1, 0, 1, "300", "must not be stored", CancellationToken.None);
            Assert.Null((await store.TryResolveAsync(id))!.Content);
        }

        await using (var database = new SqliteDatabase(files.Path))
        {
            var store = new MessageIdStore(database, new MessageIdStoreOptions
            {
                StoreMessageContent = true,
                MaxMessageContentLength = 3
            });
            var id = await store.GetOrCreateAsync("qq-100", "private", "200", 2, 0, 2, "300", "A\U0001F600BC", CancellationToken.None);
            var content = (await store.TryResolveAsync(id))!.Content;
            Assert.Equal("A\U0001F600", content);
            Assert.Equal(3, content!.Length);
        }
    }

    [Fact]
    public async Task IdentityValuesAreStoredAsParametersNotSql()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database);
        const string maliciousPeer = "200'); DROP TABLE message_ids; --";

        var id = await store.GetOrCreateAsync("qq-100", "private", maliciousPeer, 1, 0, 1, "300", CancellationToken.None);

        Assert.Equal(maliciousPeer, (await store.TryResolveAsync(id))!.Key.PeerId);
    }

    [Fact]
    public async Task CancellationIsNotReportedAsSuccessfulResolution()
    {
        using var files = new TemporarySqliteDatabase();
        await using var database = new SqliteDatabase(files.Path);
        var store = new MessageIdStore(database);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.GetOrCreateAsync("qq-100", "private", "200", 1, 0, 1, "300", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.TryResolveAsync(1, cancellation.Token));
    }

    private static long ReadUserVersion(SqliteDatabase database)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
