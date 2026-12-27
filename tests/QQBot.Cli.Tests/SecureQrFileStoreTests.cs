using System.Text;
using System.Runtime.InteropServices;
using QQBot.Cli;
using Xunit;

namespace QQBot.Cli.Tests;

public sealed class SecureQrFileStoreTests
{
    private static readonly byte[] MinimalPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Fact]
    public void WritesOwnerOnlyPngInPrivateDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "qqbot-cli-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = SecureQrFileStore.Write(root, "test-1", MinimalPng);
            Assert.Equal(Path.Combine(root, "login-qrcodes", "test-1.png"), path);
            Assert.Equal(MinimalPng, File.ReadAllBytes(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
            Assert.DoesNotContain(Path.GetDirectoryName(path)!, Directory.EnumerateFiles(root, "*.tmp"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    [InlineData("bad/name")]
    public void RejectsUnsafeAccountIds(string account)
    {
        Assert.Throws<UnavailableException>(() => SecureQrFileStore.Write(Path.GetTempPath(), account, MinimalPng));
    }

    [Fact]
    public void RejectsNonPngAndOversizedPayload()
    {
        Assert.Throws<UnavailableException>(() => SecureQrFileStore.Write(Path.GetTempPath(), "test", Encoding.ASCII.GetBytes("not a png")));
        Assert.Throws<UnavailableException>(() => SecureQrFileStore.Write(Path.GetTempPath(), "test", new byte[SecureQrFileStore.MaximumPngBytes + 1]));
    }
}
