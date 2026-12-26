using System.Runtime.InteropServices;
using Xunit;

namespace QQBot.Native.Tests;

public sealed class NativeAbiTests
{
    [NativeFact]
    public void NativeAndManagedAbiAreCompatible()
    {
        NativeTestSupport.RequireNative();
        NativeAbiInfo info = NativeCryptoInterop.AbiInfo;

        Assert.Equal((uint)Marshal.SizeOf<NativeAbiInfo>(), info.StructSize);
        Assert.Equal(1u, info.AbiVersion);
        Assert.Equal((uint)IntPtr.Size, info.PointerSize);
        Assert.Equal(4u, info.IntSize);
        Assert.Equal(1u, info.EndianMarker);
        Assert.Equal(160ul, info.MaterialCacheSize);
        Assert.Equal(88ul, info.CachedResultSize);
        Assert.Equal(144u, info.MaterialCacheTokenOffset);
        Assert.Equal(156u, info.MaterialCacheReadyOffset);
        Assert.Equal(12u, info.CachedResultSignOffset);
        Assert.Equal(80u, info.CachedResultTokenSizeOffset);
        Assert.Equal(84u, info.CachedResultExtraSizeOffset);
    }

    [NativeFact]
    public void EveryManagedEntryPointHasANativeExport()
    {
        NativeTestSupport.RequireNative();
        IntPtr library = NativeLoader.EnsureLoaded();
        string[] exports =
        [
            "qqwp_md5", "qqwp_tea_encrypt", "qqwp_tea_decrypt", "qqwp_ecdh",
            "qqwp_energy_login", "qqwp_energy_subcmd", "qqwp_signer_prepare",
            "qqwp_build_reserve", "qqwp_webp_get_info", "qqwp_webp_decode_bgra",
            "qqwp_get_abi_info", "qqwp_core_selftest"
        ];
        foreach (string export in exports)
            Assert.NotEqual(IntPtr.Zero, NativeLibrary.GetExport(library, export));
    }
}
