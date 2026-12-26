using System.Runtime.InteropServices;
using Xunit;

namespace QQBot.Native.Tests;

public sealed class NativeLoaderTests
{
    [Fact]
    public void ProbePlanUsesPlatformNamesAndRidDirectories()
    {
        string root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        string[] paths = NativeProbePlan.CandidatePaths(
            [root], OSPlatform.Linux, "x64", "linux-x64", null).ToArray();

        Assert.Contains(Path.Combine(root, "libqqwp_native.so"), paths);
        Assert.Contains(Path.Combine(root, "runtimes", "linux-x64", "native", "libqqwp_native.so"), paths);
        Assert.Contains(Path.Combine(root, "native", "linux-x64", "libqqwp_native.so"), paths);
        Assert.Equal(paths.Length, paths.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ProbePlanSupportsAllRequestedPlatformNames()
    {
        string root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        string[] windows = NativeProbePlan.CandidatePaths(
            [root], OSPlatform.Windows, "x64", "win-x64", null).ToArray();
        string[] mac = NativeProbePlan.CandidatePaths(
            [root], OSPlatform.OSX, "arm64", "osx-arm64", null).ToArray();

        Assert.Contains(Path.Combine(root, "qqwp_native.dll"), windows);
        Assert.Contains(Path.Combine(root, "runtimes", "win-x64", "native", "qqwp_native.dll"), windows);
        Assert.Contains(Path.Combine(root, "libqqwp_native.dylib"), mac);
        Assert.Contains(Path.Combine(root, "runtimes", "osx-arm64", "native", "libqqwp_native.dylib"), mac);
    }

    [Fact]
    public void ExplicitLibraryPathHasPriority()
    {
        string root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        string explicitPath = Path.Combine(root, "custom", "libqqwp_native.so");
        string first = NativeProbePlan.CandidatePaths(
            [root], OSPlatform.Linux, "x64", "linux-x64", explicitPath).First();
        Assert.Equal(Path.GetFullPath(explicitPath), first);
    }

    [Fact]
    public void InvalidArgumentsFailBeforeNativeCalls()
    {
        Assert.Throws<ArgumentException>(() => NativeCryptoInterop.TeaEncrypt(new byte[15], []));
        Assert.Throws<ArgumentException>(() => NativeCryptoInterop.TeaEncrypt(new byte[16], [], new byte[8]));
        Assert.False(NativeCryptoInterop.TryTeaDecrypt(new byte[16], new byte[15], out _));
        Assert.Throws<ArgumentException>(() => NativeCryptoInterop.Ecdh(
            Enumerable.Repeat((byte)3, 65).ToArray(), out _, out _));
    }
}
