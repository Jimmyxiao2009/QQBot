using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Text.Json;
using QQBot.Host.Configuration;

namespace QQBot.Host.Logging;

public sealed record StructuredLogEntry(DateTimeOffset TimestampUtc, string Level, string Category, string Message, IReadOnlyDictionary<string, string?>? Properties = null);

/// <summary>In-memory and disk logs are bounded independently; failures are contained and never fabricate success.</summary>
public sealed class BoundedStructuredLog : IDisposable
{
    private readonly LoggingConfiguration _configuration;
    private readonly LogRedactor _redactor;
    private readonly int _capacity;
    private readonly ConcurrentQueue<StructuredLogEntry> _recent = new();
    private readonly ConcurrentBag<Task> _diskTasks = new();
    private readonly SemaphoreSlim _diskGate = new(1, 1);
    private readonly Channel<StructuredLogEntry> _live;
    private long _sequence;

    public BoundedStructuredLog(LoggingConfiguration configuration, LogRedactor? redactor = null, int capacity = 2000, int liveCapacity = 512)
    {
        _configuration = configuration;
        _capacity = capacity;
        _redactor = redactor ?? new LogRedactor();
        Directory.CreateDirectory(configuration.Directory);
        var channel = System.Threading.Channels.Channel.CreateBounded<StructuredLogEntry>(new BoundedChannelOptions(liveCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false
        });
        _live = channel;
        ChannelReader = channel.Reader;
    }

    public ChannelReader<StructuredLogEntry> ChannelReader { get; }

    public void Write(string level, string category, string message, IReadOnlyDictionary<string, string?>? properties = null)
    {
        var redactedProperties = properties?.ToDictionary(x => _redactor.Redact(x.Key), x => x.Value is null ? null : _redactor.Redact(x.Value));
        var entry = new StructuredLogEntry(DateTimeOffset.UtcNow, _redactor.Redact(level), _redactor.Redact(category),
            _redactor.Redact(message), redactedProperties);
        _recent.Enqueue(entry);
        while (_recent.Count > _capacity) _recent.TryDequeue(out _);
        _live.Writer.TryWrite(entry);
        var diskTask = WriteDiskAsync(entry);
        _diskTasks.Add(diskTask);
        _ = diskTask.ContinueWith(completed => _diskTasks.TryTake(out _), TaskScheduler.Default);
    }

    public IReadOnlyList<StructuredLogEntry> Query(string? category = null, string? level = null, DateTimeOffset? since = null, int limit = 200,
        string? accountId = null, string? search = null)
    {
        limit = Math.Clamp(limit, 1, 1000);
        return _recent.Where(x => (category is null || x.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
                (level is null || x.Level.Equals(level, StringComparison.OrdinalIgnoreCase)) && (since is null || x.TimestampUtc >= since) &&
                (accountId is null || (x.Properties?.TryGetValue("account", out var account) == true && account == accountId)) &&
                (search is null || x.Message.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .TakeLast(limit).ToList();
    }

    private async Task WriteDiskAsync(StructuredLogEntry entry)
    {
        await _diskGate.WaitAsync();
        try
        {
            var path = Path.Combine(_configuration.Directory, "host.log");
            if (File.Exists(path) && new FileInfo(path).Length + entry.Message.Length + 1024 > _configuration.MaxFileBytes)
            {
                for (var i = _configuration.RetainedFiles - 1; i >= 1; i--)
                {
                    var source = i == 1 ? path : Path.Combine(_configuration.Directory, $"host.{i - 1}.log");
                    var destination = Path.Combine(_configuration.Directory, $"host.{i}.log");
                    if (File.Exists(source)) File.Move(source, destination, true);
                }
            }
            await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
            await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(entry));
            await stream.WriteAsync("\n"u8.ToArray());
            stream.Flush(flushToDisk: true);
            Interlocked.Increment(ref _sequence);
            DeleteOldLogs();
        }
        catch (Exception ex)
        {
            var message = _redactor.Redact("Structured log disk write failed: " + ex.Message);
            System.Diagnostics.Trace.TraceWarning(message);
        }
        finally { _diskGate.Release(); }
    }

    private void DeleteOldLogs()
    {
        var files = Directory.EnumerateFiles(_configuration.Directory, "host*.log").OrderByDescending(File.GetLastWriteTimeUtc).ToList();
        foreach (var file in files.Skip(_configuration.RetainedFiles)) File.Delete(file);
    }

    public void Dispose() => _diskGate.Dispose();

    public async Task DrainAsync()
    {
        var pending = _diskTasks.ToArray();
        await Task.WhenAll(pending);
        foreach (var completed in pending) _diskTasks.TryTake(out _);
    }
}
