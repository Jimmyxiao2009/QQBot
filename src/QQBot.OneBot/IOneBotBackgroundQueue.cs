namespace QQBot.OneBot;

/// <summary>
/// Host-owned bounded queue for OneBot <c>_async</c> calls. Enqueue must not run work inline;
/// the returned token belongs to the queued execution and must be honored by the work callback.
/// </summary>
public interface IOneBotBackgroundQueue
{
    ValueTask EnqueueAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken);
}
