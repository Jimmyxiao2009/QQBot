using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace QQBot.Native;

/// <summary>Stable, cdecl, cross-platform facade over the upstream C exports.</summary>
public static class NativeCryptoInterop
{
    private static readonly object EcdhGate = new();
    private static NativeAbiInfo? _abiInfo;

    public static NativeAbiInfo AbiInfo
    {
        get
        {
            _ = NativeLoader.EnsureLoaded();
            if (_abiInfo is not { } cached)
            {
                if (NativeExports.GetAbiInfo(out NativeAbiInfo info) == 0)
                    throw new InvalidOperationException("qqwp_get_abi_info failed.");
                info.EnsureCompatible();
                _abiInfo = cached = info;
            }
            return cached;
        }
    }

    public static bool WebPAvailable => AbiInfo.HasWebP;

    public static byte[] Md5(byte[]? data)
    {
        byte[] source = data ?? [];
        byte[] output = new byte[16];
        _ = NativeLoader.EnsureLoaded();
        if (NativeExports.Md5(source, (uint)source.Length, output) == 0)
            throw new InvalidOperationException("qqwp_md5 failed.");
        return output;
    }

    public static byte[] Md5Ascii(string? text) => Md5(Encoding.ASCII.GetBytes(text ?? string.Empty));

    public static byte[] TeaEncrypt(byte[] key, byte[]? plain, byte[]? pad = null)
    {
        RequireExactLength(key, 16, "key");
        byte[] source = plain ?? [];
        byte[] padding = pad ?? RandomNumberGenerator.GetBytes(9);
        RequireExactLength(padding, 9, "pad");
        byte[] output = new byte[checked(source.Length + 32)];
        _ = NativeLoader.EnsureLoaded();
        if (NativeExports.TeaEncrypt(key, source, (uint)source.Length, padding, output, (uint)output.Length, out uint written) == 0 ||
            written > output.Length)
            throw new InvalidOperationException("qqwp_tea_encrypt failed.");
        return output[..(int)written];
    }

    public static bool TryTeaDecrypt(byte[] key, byte[]? cipher, [NotNullWhen(true)] out byte[]? plain)
    {
        plain = null;
        if (key is null || key.Length != 16 || cipher is null || cipher.Length < 16 || (cipher.Length & 7) != 0)
            return false;
        byte[] output = new byte[cipher.Length];
        _ = NativeLoader.EnsureLoaded();
        if (NativeExports.TeaDecrypt(key, cipher, (uint)cipher.Length, output, (uint)output.Length, out uint written) == 0 ||
            written > output.Length)
            return false;
        plain = output[..(int)written];
        return true;
    }

    public static byte[] TeaDecrypt(byte[] key, byte[] cipher)
        => TryTeaDecrypt(key, cipher, out byte[]? plain)
            ? plain
            : throw new InvalidOperationException("qqwp_tea_decrypt failed.");

    public static void Ecdh(byte[] serverPublicKey, out byte[] clientPublicKey, out byte[] shareKey)
    {
        ValidateServerPublicKey(serverPublicKey);
        // The upstream wrapper has a process-global deterministic RNG state.
        // Serialize native calls rather than pretending the C ABI is reentrant.
        lock (EcdhGate)
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                byte[] privateKey = RandomNumberGenerator.GetBytes(32);
                byte[] seed = RandomNumberGenerator.GetBytes(64);
                if (TryEcdh(privateKey, serverPublicKey, seed, out clientPublicKey, out shareKey))
                    return;
            }
        }
        throw new InvalidOperationException("ECDH key exchange failed.");
    }

    /// <summary>Deterministic overload for protocol tests; not a general RNG API.</summary>
    public static bool TryEcdh(byte[] privateKey, byte[] serverPublicKey, byte[] rngSeed,
        out byte[] clientPublicKey, out byte[] shareKey)
    {
        RequireExactLength(privateKey, 32, "privateKey");
        ValidateServerPublicKey(serverPublicKey);
        RequireExactLength(rngSeed, 64, "rngSeed");
        byte[] client = new byte[65];
        byte[] shared = new byte[16];
        _ = NativeLoader.EnsureLoaded();
        lock (EcdhGate)
        {
            if (NativeExports.Ecdh(privateKey, serverPublicKey, client, shared, rngSeed) == 0)
            {
                clientPublicKey = [];
                shareKey = [];
                return false;
            }
        }
        clientPublicKey = client;
        shareKey = shared;
        return true;
    }

    public static byte[] EnergyLogin(uint utcSeconds, uint uin, byte[] guid)
        => EnergySubcmd(utcSeconds, uin, guid, 9);

    public static byte[] EnergySubcmd(uint utcSeconds, uint uin, byte[] guid, uint subcmd)
    {
        RequireExactLength(guid, 16, "guid");
        byte[] seed = RandomNumberGenerator.GetBytes(4);
        return EnergySubcmd(SeedFrom(seed, 0), utcSeconds, SeedFrom(seed, 2), uin, guid, subcmd);
    }

    internal static byte[] EnergySubcmd(uint randomSeed, uint utcSeconds, uint maskSeed,
        uint uin, byte[] guid, uint subcmd)
    {
        RequireExactLength(guid, 16, "guid");
        byte[] output = new byte[68];
        _ = NativeLoader.EnsureLoaded();
        int ok = subcmd == 9
            ? NativeExports.EnergyLogin(randomSeed, utcSeconds, maskSeed, uin, guid, output)
            : NativeExports.EnergySubcmd(randomSeed, utcSeconds, maskSeed, uin, guid, subcmd, output);
        if (ok == 0)
            throw new InvalidOperationException($"qqwp_energy_subcmd({subcmd}) failed.");
        return output;
    }

    public static bool TryGetWebPInfo(byte[] data, out uint width, out uint height)
    {
        width = height = 0;
        if (data is null || data.Length < 12)
            return false;
        _ = AbiInfo; // Loading errors remain visible; disabled WebP returns false.
        return NativeExports.WebPGetInfo(data, (uint)data.Length, out width, out height) != 0 &&
               width > 0 && height > 0;
    }

    public static bool TryDecodeWebP(byte[] data, out byte[]? bgraPremultiplied, out uint width, out uint height)
    {
        bgraPremultiplied = null;
        width = height = 0;
        if (data is null || data.Length < 12 || !TryGetWebPInfo(data, out uint infoWidth, out uint infoHeight))
            return false;
        ulong required = (ulong)infoWidth * infoHeight * 4;
        const ulong maximum = 64UL * 1024UL * 1024UL;
        if (required == 0 || required > maximum)
            return false;
        byte[] buffer = new byte[(int)required];
        if (NativeExports.WebPDecodeBgra(data, (uint)data.Length, buffer, (uint)buffer.Length,
                out uint outWidth, out uint outHeight) == 0 || outWidth == 0 || outHeight == 0)
            return false;
        bgraPremultiplied = buffer;
        width = outWidth;
        height = outHeight;
        return true;
    }

    public static NativeSelfCheckResult SelfCheck(bool requireWebP = false)
    {
        _ = AbiInfo;
        if (NativeExports.CoreSelfTest(out NativeCoreResults core) == 0 || core.Failed != 0 || core.Checks == 0)
            return NativeSelfCheckResult.CreateFailure(
                $"Core vectors failed: checks={core.Checks}, failed={core.Failed}.", core);

        byte[] expectedMd5 = [0x90, 0x01, 0x50, 0x98, 0x3C, 0xD2, 0x4F, 0xB0,
            0xD6, 0x96, 0x3F, 0x7D, 0x28, 0xE1, 0x7F, 0x72];
        if (!Md5Ascii("abc").AsSpan().SequenceEqual(expectedMd5))
            return NativeSelfCheckResult.CreateFailure("MD5 vector mismatch.", core);

        byte[] key = Enumerable.Range(1, 16).Select(static x => (byte)x).ToArray();
        byte[] message = Encoding.ASCII.GetBytes("Hello QQWP portable TEA!");
        byte[] encrypted = TeaEncrypt(key, message, Enumerable.Range(11, 9).Select(static x => (byte)x).ToArray());
        if (!TeaDecrypt(key, encrypted).AsSpan().SequenceEqual(message))
            return NativeSelfCheckResult.CreateFailure("TEA round-trip mismatch.", core);

        byte[] generator =
        [
            4,
            0x6B, 0x17, 0xD1, 0xF2, 0xE1, 0x2C, 0x42, 0x47, 0xF8, 0xBC, 0xE6, 0xE5, 0x63, 0xA4, 0x40, 0xF2,
            0x77, 0x03, 0x7D, 0x81, 0x2D, 0xEB, 0x33, 0xA0, 0xF4, 0xA1, 0x39, 0x45, 0xD8, 0x98, 0xC2, 0x96,
            0x4F, 0xE3, 0x42, 0xE2, 0xFE, 0x1A, 0x7F, 0x9B, 0x8E, 0xE7, 0xEB, 0x4A, 0x7C, 0x0F, 0x9E, 0x16,
            0x2B, 0xCE, 0x33, 0x57, 0x6B, 0x31, 0x5E, 0xCE, 0xCB, 0xB6, 0x40, 0x68, 0x37, 0xBF, 0x51, 0xF5
        ];
        byte[] privateA = Enumerable.Range(0x11, 32).Select(static x => (byte)x).ToArray();
        byte[] privateB = Enumerable.Range(0x41, 32).Select(static x => (byte)x).ToArray();
        byte[] seed = Enumerable.Range(0x80, 64).Select(static x => (byte)x).ToArray();
        if (!TryEcdh(privateA, generator, seed, out byte[] publicA, out _) ||
            !TryEcdh(privateB, generator, seed, out byte[] publicB, out _) ||
            !TryEcdh(privateA, publicB, seed, out _, out byte[] shareA) ||
            !TryEcdh(privateB, publicA, seed, out _, out byte[] shareB) ||
            !shareA.AsSpan().SequenceEqual(shareB))
            return NativeSelfCheckResult.CreateFailure("ECDH vector mismatch.", core);

        byte[] guid =
        [
            0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x40, 0x80,
            0x90, 0xA0, 0xB0, 0xC0, 0xD0, 0xE0, 0xF0, 0x01
        ];
        byte[] login = EnergySubcmd(123000, 1734096000, 456000, 100000001, guid, 9);
        byte[] sub9 = EnergySubcmd(123000, 1734096000, 456000, 100000001, guid, 9);
        byte[] sub15 = EnergySubcmd(123000, 1734096000, 456000, 100000001, guid, 15);
        if (!login.AsSpan().SequenceEqual(sub9) || login.AsSpan().SequenceEqual(sub15))
            return NativeSelfCheckResult.CreateFailure("Energy subcommand vectors failed.", core);

        byte[] state = new byte[256];
        byte[] body = [0x08, 0x01, 0x12, 0x04, (byte)'t', (byte)'e', (byte)'s', (byte)'t'];
        byte[] reserve = new byte[1024];
        if (NativeExports.SignerPrepare(state, guid, 1734096000, [1, 2, 3, 4, 5]) == 0 ||
            NativeExports.BuildReserve(state, 100000001, body, (uint)body.Length, 123000,
                1734096005, 456000, reserve, (uint)reserve.Length, out uint reserveLength) == 0 ||
            reserveLength <= 68 || reserveLength > reserve.Length)
            return NativeSelfCheckResult.CreateFailure("Signer vector failed.", core);

        if (!AbiInfo.HasWebP)
            return requireWebP
                ? NativeSelfCheckResult.CreateFailure("WebP was requested but this library was built without it.", core)
                : NativeSelfCheckResult.Success(core, NativeWebPCheck.Disabled);

        byte[] webp =
        [
            (byte)'R', (byte)'I', (byte)'F', (byte)'F', 24, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P',
            (byte)'V', (byte)'P', (byte)'8', (byte)'L', 12, 0, 0, 0,
            0x2F, 0x00, 0x00, 0x00, 0x00, 0x28, 0x60, 0x81, 0x0A, 0xDC, 0xFF, 0x00
        ];
        byte[] expectedPixel = [0xC0, 0x80, 0x40, 0xFF];
        if (!TryDecodeWebP(webp, out byte[]? bgra, out uint width, out uint height) ||
            width != 1 || height != 1 || bgra is null || !bgra.AsSpan(0, 4).SequenceEqual(expectedPixel))
            return NativeSelfCheckResult.CreateFailure("WebP vector mismatch.", core);
        return NativeSelfCheckResult.Success(core, NativeWebPCheck.Passed);
    }

    private static void ValidateServerPublicKey(byte[] serverPublicKey)
    {
        RequireExactLength(serverPublicKey, 65, "serverPublicKey");
        if (serverPublicKey[0] != 4)
            throw new ArgumentException("ECDH public key must use uncompressed P-256 form (0x04).", nameof(serverPublicKey));
    }

    private static uint SeedFrom(byte[] seed, int offset)
        => (uint)(((seed[offset] << 8) | seed[offset + 1]) % 1000) * 1000;

    private static void RequireExactLength(byte[]? value, int length, string name)
    {
        if (value is null || value.Length != length)
            throw new ArgumentException($"{name} must contain exactly {length} bytes.", name);
    }
}

public enum NativeWebPCheck { Disabled, Passed }

public sealed record NativeSelfCheckResult(bool Succeeded, string? Failure, uint CoreChecks, NativeWebPCheck WebPCheck)
{
    internal static NativeSelfCheckResult CreateFailure(string message, NativeCoreResults core)
        => new(false, message, core.Checks, NativeWebPCheck.Disabled);

    internal static NativeSelfCheckResult Success(NativeCoreResults core, NativeWebPCheck webp)
        => new(true, null, core.Checks, webp);
}
