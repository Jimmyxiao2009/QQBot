using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using QQBot.Core.Identity;

namespace QQBot.Core.Events;

public enum EventBackpressureMode { Wait, DropOldest }

/// <summary>Bounded event queue with account-scoped deduplication and explicit backpressure.</summary>
public sealed class BoundedBotEventChannel
{
    private const int MinimumDeduplicationWindow = 256;
    private readonly Channel<BotEvent> _channel;
    private readonly Dictionary<string, LinkedListNode<string>> _known = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inflight = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _knownOrder = new();
    private readonly EventBackpressureMode _mode;
    private readonly object _gate = new();
    private readonly ChannelReader<BotEvent> _reader;

    public BoundedBotEventChannel(int capacity, EventBackpressureMode mode = EventBackpressureMode.Wait)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        Capacity = capacity;
        _mode = mode;
        _channel = Channel.CreateBounded<BotEvent>(new BoundedChannelOptions(capacity)
        {
            // DropOldest is performed explicitly so evicted event identities can be removed from deduplication.
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = false,
            SingleReader = false,
            AllowSynchronousContinuations = false
        });
        _reader = new SynchronizedReader(_channel.Reader, _gate);
    }

    public int Capacity { get; }
    public ChannelReader<BotEvent> Reader => _reader;
    public Task Completion => _channel.Reader.Completion;
    public void TryComplete(Exception? error = null) => _channel.Writer.TryComplete(error);

    /// <summary>Waits for a free slot. In DropOldest mode a full queue evicts only its oldest event.</summary>
    public bool TryWrite(BotEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var identity = Identity(item);
        lock (_gate)
        {
            if (_known.ContainsKey(identity) || _inflight.Contains(identity))
                return false;
            if (!_channel.Writer.TryWrite(item))
            {
                if (_mode != EventBackpressureMode.DropOldest || !TryDropOne() || !_channel.Writer.TryWrite(item))
                    return false;
            }
            Remember(identity);
            return true;
        }
    }

    /// <summary>Waits for capacity in Wait mode; drops the oldest event only when full in DropOldest mode.</summary>
    public async ValueTask<bool> WriteAsync(BotEvent item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var identity = Identity(item);
        if (_mode == EventBackpressureMode.DropOldest)
            return TryWrite(item);
        lock (_gate)
        {
            if (_known.ContainsKey(identity) || !_inflight.Add(identity))
                return false;
        }
        try
        {
            await _channel.Writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                Remember(identity);
            return true;
        }
        finally
        {
            lock (_gate)
                _inflight.Remove(identity);
        }
    }

    // Called only while holding _gate.
    private bool TryDropOne()
    {
        if (!_channel.Reader.TryRead(out var dropped))
            return false;
        Forget(Identity(dropped));
        return true;
    }

    // Called only while holding _gate.
    private void Remember(string identity)
    {
        if (!_known.TryAdd(identity, _knownOrder.AddLast(identity)))
            return;
        while (_knownOrder.Count > Math.Max(Capacity, MinimumDeduplicationWindow))
        {
            var oldest = _knownOrder.First!;
            _knownOrder.RemoveFirst();
            _known.Remove(oldest.Value);
        }
    }

    private void Forget(string identity)
    {
        if (!_known.Remove(identity, out var node))
            return;
        _knownOrder.Remove(node);
    }

    private static string Identity(BotEvent item) => item.AccountId.Value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ":" + item.AccountId.Value + item.EventKey;

    private sealed class SynchronizedReader(ChannelReader<BotEvent> inner, object gate) : ChannelReader<BotEvent>
    {
        public override bool TryRead([MaybeNullWhen(false)] out BotEvent item)
        {
            lock (gate)
            {
                if (!inner.TryRead(out item))
                    return false;
                return true;
            }
        }

        public override ValueTask<BotEvent> ReadAsync(CancellationToken cancellationToken = default) => ReadAsyncCore(cancellationToken);

        private async ValueTask<BotEvent> ReadAsyncCore(CancellationToken cancellationToken)
        {
            while (true)
            {
                if (!await inner.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    await inner.Completion.ConfigureAwait(false);
                    throw new ChannelClosedException();
                }
                lock (gate)
                {
                    if (inner.TryRead(out var item))
                        return item;
                }
            }
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) => inner.WaitToReadAsync(cancellationToken);
        public override Task Completion => inner.Completion;
    }
}
