namespace QQBot.Core.Storage;

/// <summary>
/// A SQLite failure with an actionable, non-destructive recovery instruction.
/// QQBot never deletes or recreates a database after such a failure.
/// </summary>
public sealed class MessageIdStoreDatabaseException : Exception
{
    public MessageIdStoreDatabaseException(string databasePath, string message, Exception innerException)
        : base($"SQLite message store '{databasePath}' could not be used: {message} " +
               "The database was not deleted. Check file permissions and free disk space; " +
               "if corruption is reported, stop writers and restore a known-good backup " +
               "or move the damaged file aside before retrying.", innerException)
    {
        DatabasePath = databasePath;
    }

    public string DatabasePath { get; }
}
