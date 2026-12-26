using System.Runtime.InteropServices;

namespace QQBot.Native;

[StructLayout(LayoutKind.Sequential)]
public struct NativeAbiInfo
{
    public uint StructSize;
    public uint AbiVersion;
    public uint PointerSize;
    public uint IntSize;
    public uint EndianMarker;
    public uint FeatureFlags;
    public uint Reserved;
    public ulong MaterialCacheSize;
    public ulong CachedResultSize;
    public uint MaterialCacheMaterialOffset;
    public uint MaterialCacheTokenOffset;
    public uint MaterialCacheReadyOffset;
    public uint CachedResultTokenOffset;
    public uint CachedResultSignOffset;
    public uint CachedResultTokenSizeOffset;
    public uint CachedResultExtraSizeOffset;

    internal const uint CurrentAbiVersion = 1;
    internal const uint WebPFeature = 1;
    internal bool HasWebP => (FeatureFlags & WebPFeature) != 0;

    internal void EnsureCompatible()
    {
        if (StructSize != (uint)Marshal.SizeOf<NativeAbiInfo>() || AbiVersion != CurrentAbiVersion)
            throw new NativeFeatureUnavailableException(
                $"qqwp_native ABI mismatch: native size/version {StructSize}/{AbiVersion}, " +
                $"managed size/version {Marshal.SizeOf<NativeAbiInfo>()}/{CurrentAbiVersion}.");
        if (PointerSize != (uint)IntPtr.Size || IntSize != 4)
            throw new NativeFeatureUnavailableException(
                $"qqwp_native scalar ABI mismatch: pointer={PointerSize}, int={IntSize}.");
        if (EndianMarker != 1)
            throw new PlatformNotSupportedException(
                $"qqwp_native ABI {AbiVersion} supports little-endian hosts only (marker={EndianMarker}).");
        if (MaterialCacheSize != 160 || CachedResultSize != 88 ||
            MaterialCacheMaterialOffset != 0 || MaterialCacheTokenOffset != 144 ||
            MaterialCacheReadyOffset != 156 || CachedResultTokenOffset != 0 ||
            CachedResultSignOffset != 12 || CachedResultTokenSizeOffset != 80 ||
            CachedResultExtraSizeOffset != 84)
            throw new NativeFeatureUnavailableException("qqwp_native opaque state layout is incompatible.");
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeCoreResults
{
    public uint Checks;
    public uint Bits;
    public uint Varints;
    public uint Seeds;
    public uint Transforms;
    public uint Encoders;
    public uint Digests;
    public uint Signs;
    public uint StateTokens;
    public uint StateExtras;
    public uint StateResults;
    public uint Materials;
    public uint Reports;
    public uint CorrectedResults;
    public uint Failed;
}

internal static class NativeExports
{
    private const string Library = NativeProbePlan.NativeFileName;

    [DllImport(Library, EntryPoint = "qqwp_md5", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Md5([In] byte[] data, uint size, [Out] byte[] output);

    [DllImport(Library, EntryPoint = "qqwp_tea_encrypt", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int TeaEncrypt([In] byte[] key, [In] byte[] input, uint size, [In] byte[] pad,
        [Out] byte[] output, uint capacity, out uint written);

    [DllImport(Library, EntryPoint = "qqwp_tea_decrypt", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int TeaDecrypt([In] byte[] key, [In] byte[] input, uint size,
        [Out] byte[] output, uint capacity, out uint written);

    [DllImport(Library, EntryPoint = "qqwp_ecdh", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Ecdh([In] byte[] privateKey, [In] byte[] serverPublicKey,
        [Out] byte[] clientPublicKey, [Out] byte[] shareKey, [In] byte[] rngSeed);

    [DllImport(Library, EntryPoint = "qqwp_energy_login", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int EnergyLogin(uint randomSeed, uint utcSeconds, uint maskSeed, uint uin,
        [In] byte[] guid, [Out] byte[] output);

    [DllImport(Library, EntryPoint = "qqwp_energy_subcmd", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int EnergySubcmd(uint randomSeed, uint utcSeconds, uint maskSeed, uint uin,
        [In] byte[] guid, uint subcmd, [Out] byte[] output);

    [DllImport(Library, EntryPoint = "qqwp_signer_prepare", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int SignerPrepare([Out] byte[] state, [In] byte[] uuid, uint utcSeconds, [In] byte[] entropy);

    [DllImport(Library, EntryPoint = "qqwp_build_reserve", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int BuildReserve([In] byte[] state, ulong uin, [In] byte[] body, uint bodyLength,
        uint randomSeed, uint utcSeconds, uint maskSeed, [Out] byte[] output, uint capacity, out uint outputLength);

    [DllImport(Library, EntryPoint = "qqwp_webp_get_info", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int WebPGetInfo([In] byte[] data, uint size, out uint width, out uint height);

    [DllImport(Library, EntryPoint = "qqwp_webp_decode_bgra", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int WebPDecodeBgra([In] byte[] data, uint size, [Out] byte[] output, uint capacity,
        out uint width, out uint height);

    [DllImport(Library, EntryPoint = "qqwp_get_abi_info", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int GetAbiInfo(out NativeAbiInfo info);

    [DllImport(Library, EntryPoint = "qqwp_core_selftest", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int CoreSelfTest(out NativeCoreResults results);
}
