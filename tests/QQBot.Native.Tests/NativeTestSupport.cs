using Xunit;

namespace QQBot.Native.Tests;

internal static class NativeTestSupport
{
    internal static void RequireNative()
    {
        if (NativeLoader.IsAvailable)
            return;
        string message =
            "qqwp_native is unavailable. Build it with CMake and publish it beside the " +
            "test assembly or runtimes/<rid>/native; set QQWP_NATIVE_LIBRARY to an exact path.";
        throw new NativeUnavailableException("Native integration test was not skipped at discovery. " + message);
    }

    internal static void RequireWebP()
    {
        if (NativeCryptoInterop.WebPAvailable)
            return;
        string message =
            "The loaded qqwp_native was built without WebP. Configure CMake with " +
            "-DQQWP_WITH_WEBP=ON and installed system libwebp/libwebpdemux.";
        throw new NativeFeatureUnavailableException("WebP integration test was not skipped at discovery. " + message);
    }

    internal static string? NativeSkipReason(bool requireWebP)
    {
        if (!NativeLoader.IsAvailable)
        {
            return Environment.GetEnvironmentVariable("QQWP_REQUIRE_NATIVE") == "1"
                ? null
                : "qqwp_native is unavailable; build/publish it or set QQWP_NATIVE_LIBRARY. " +
                  "Explicit discovery-time skip (set QQWP_REQUIRE_NATIVE=1 in CI).";
        }
        if (requireWebP && !NativeCryptoInterop.WebPAvailable)
        {
            return Environment.GetEnvironmentVariable("QQWP_REQUIRE_WEBP") == "1"
                ? null
                : "qqwp_native was built without WebP; use -DQQWP_WITH_WEBP=ON. " +
                  "Explicit discovery-time skip (set QQWP_REQUIRE_WEBP=1 on the WebP runner).";
        }
        return null;
    }
}

/// <summary>xUnit v2 discovery-time skip; no unsupported dynamic-skip API.</summary>
public sealed class NativeFactAttribute : FactAttribute
{
    public NativeFactAttribute() => Skip = NativeTestSupport.NativeSkipReason(requireWebP: false);
}

/// <summary>Requires the WebP feature bit unless CI explicitly requires it.</summary>
public sealed class NativeWebPFactAttribute : FactAttribute
{
    public NativeWebPFactAttribute() => Skip = NativeTestSupport.NativeSkipReason(requireWebP: true);
}
