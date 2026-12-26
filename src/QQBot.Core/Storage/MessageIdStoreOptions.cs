namespace QQBot.Core.Storage;

/// <summary>
/// Controls explicit cleanup and optional, bounded message-body persistence.
/// Cleanup is never implicit in GetOrCreateAsync: callers decide when to run it.
/// </summary>
public sealed record MessageIdStoreOptions
{
    /// <summary>Message bodies are not persisted unless explicitly enabled.</summary>
    public bool StoreMessageContent { get; init; }

    /// <summary>Maximum UTF-16 characters retained for one message body.</summary>
    public int MaxMessageContentLength { get; init; } = 4096;

    /// <summary>Default maximum age used by parameterless CleanupAsync.</summary>
    public TimeSpan? Retention { get; init; } = TimeSpan.FromDays(30);

    /// <summary>Default global row limit used by parameterless CleanupAsync.</summary>
    public int? MaxRecords { get; init; } = 100_000;

    internal void Validate()
    {
        if (MaxMessageContentLength is < 1 or > 1_048_576)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxMessageContentLength),
                "Message content length must be between 1 and 1,048,576 characters.");
        }

        if (Retention is { } retention && retention <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Retention),
                "Message retention must be positive when specified.");
        }

        if (MaxRecords is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxRecords),
                "The message row limit must be positive when specified.");
        }
    }
}
