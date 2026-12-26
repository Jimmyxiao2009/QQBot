namespace QQBot.Host.Tests;

/// <summary>Creates a unique per-test directory and removes it during cleanup.</summary>
internal sealed class TestTemporaryDirectory : IDisposable
{
    public TestTemporaryDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "qqbot-host-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
