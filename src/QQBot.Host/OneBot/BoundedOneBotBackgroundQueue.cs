using System.Threading.Channels;
using QQBot.Host.Logging;
using QQBot.OneBot;

namespace QQBot.Host.OneBot;

/// <summary>Single-worker bounded queue. Rejections are explicit; shutdown drains accepted work.</summary>
public sealed class BoundedOneBotBackgroundQueue : QQBot.OneBot.IOneBotBackgroundQueue, IDisposable
{
    private readonly Channel<Func<CancellationToken, Task>> _queue;
    private readonly Task _worker;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly BoundedStructuredLog _log;
    private readonly object _acceptGate = new();
    private int _accepting = 1;
    private long _completed, _failed;

    public BoundedOneBotBackgroundQueue(BoundedStructuredLog log, int capacity = 128)
    {
        if (capacity is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(capacity));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _queue = Channel.CreateBounded<Func<CancellationToken, Task>>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _worker = Task.Run(ProcessAsync);
    }

    public int PendingCount => _queue.Reader.Count;
    public long CompletedCount => Interlocked.Read(ref _completed);
    public long FailedCount => Interlocked.Read(ref _failed);

    public ValueTask EnqueueAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryEnqueue(work)) throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "The background OneBot queue is full or stopping.");
        return ValueTask.CompletedTask;
    }

    public bool TryEnqueue(Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_acceptGate)
        {
            if (Volatile.Read(ref _accepting) == 0 || !_queue.Writer.TryWrite(work)) return false;
            return true;
        }
    }

    private async Task ProcessAsync()
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(_shutdown.Token))
            {
                try
                {
                    await item(_shutdown.Token);
                    Interlocked.Increment(ref _completed);
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _failed);
                    try { _log.Write("error", "onebot.async", "Background OneBot action failed.", new Dictionary<string, string?> { ["error"] = ex.Message }); }
                    catch (Exception logError) { System.Diagnostics.Trace.TraceError("Background OneBot log sink failed: " + logError.Message); }
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_acceptGate) Volatile.Write(ref _accepting, 0);
        _queue.Writer.TryComplete();
        await _worker.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _queue.Writer.TryComplete();
        _shutdown.Dispose();
    }
}
