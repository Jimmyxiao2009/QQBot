using System.Runtime.InteropServices;

namespace QQBot.Native;

internal static class NativeProbePlan
{
    internal const string NativeFileName = "qqwp_native";

    internal static string[] FileNames(OSPlatform platform) => platform == OSPlatform.Windows
        ? [NativeFileName + ".dll", "lib" + NativeFileName + ".dll"]
        : platform == OSPlatform.OSX
            ? ["lib" + NativeFileName + ".dylib", NativeFileName]
            : ["lib" + NativeFileName + ".so", NativeFileName];

    internal static string[] RuntimeIds(OSPlatform platform, string architecture)
    {
        var prefix = platform == OSPlatform.Windows ? "win"
            : platform == OSPlatform.OSX ? "osx" : "linux";
        string[] candidates = architecture switch
        {
            "x64" or "X86_64" => [$"{prefix}-x64"],
            "x86" => [$"{prefix}-x86"],
            "arm64" or "ARM64" => [$"{prefix}-arm64"],
            "arm" => [$"{prefix}-arm"],
            _ => [],
        };
        if (platform == OSPlatform.Linux && candidates.Length > 0)
            candidates = [.. candidates, .. candidates.Select(static x => x + "-musl")];
        return candidates;
    }

    internal static IEnumerable<string> RelativeProbePaths(string fileName, string runtimeId)
    {
        yield return fileName;
        yield return Path.Combine("native", fileName);
        yield return Path.Combine("runtimes", runtimeId, "native", fileName);
        yield return Path.Combine(runtimeId, "native", fileName);
        yield return Path.Combine("native", runtimeId, fileName);
    }
}
