using QQBot.Host.Configuration;
using QQBot.Host.Logging;

namespace QQBot.Host.Tests;

internal sealed class TestLogScope : IAsyncDisposable
{
    private readonly TestTemporaryDirectory _temporary;
    public BoundedStructuredLog Log { get; }

    public TestLogScope()
    {
        _temporary = new TestTemporaryDirectory();
        Log = new BoundedStructuredLog(new LoggingConfiguration { Directory = _temporary.Path });
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            var expected = Log.Query(limit: 1000).Count;
            var path = System.IO.Path.Combine(_temporary.Path, "host.log");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (expected > 0 && (!File.Exists(path) || (await File.ReadAllLinesAsync(path, timeout.Token)).Length < expected))
                await Task.Delay(10, timeout.Token);
        }
        finally
        {
            Log.Dispose();
            _temporary.Dispose();
        }
    }
}
