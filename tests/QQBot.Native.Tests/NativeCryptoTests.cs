using System.Text;
using Xunit;

namespace QQBot.Native.Tests;

public sealed class NativeCryptoTests
{
    [NativeFact]
    public void Md5MatchesOriginalVector()
    {
        NativeTestSupport.RequireNative();
        byte[] expected = [0x90, 0x01, 0x50, 0x98, 0x3C, 0xD2, 0x4F, 0xB0,
            0xD6, 0x96, 0x3F, 0x7D, 0x28, 0xE1, 0x7F, 0x72];
        Assert.Equal(expected, NativeCryptoInterop.Md5Ascii("abc"));
    }

    [NativeFact]
    public void TeaRoundTripsAndRejectsTampering()
    {
        NativeTestSupport.RequireNative();
        byte[] key = Enumerable.Range(1, 16).Select(static x => (byte)x).ToArray();
        byte[] plain = Encoding.ASCII.GetBytes("Hello QQWP portable TEA!");
        byte[] cipher = NativeCryptoInterop.TeaEncrypt(key, plain,
            Enumerable.Range(11, 9).Select(static x => (byte)x).ToArray());
        Assert.Equal(plain, NativeCryptoInterop.TeaDecrypt(key, cipher));
        cipher[^1] ^= 0x80;
        Assert.False(NativeCryptoInterop.TryTeaDecrypt(key, cipher, out _));
    }

    [NativeFact]
    public void DeterministicEcdhPartiesAgree()
    {
        NativeTestSupport.RequireNative();
        byte[] generator =
        [
            4,
            0x6B, 0x17, 0xD1, 0xF2, 0xE1, 0x2C, 0x42, 0x47, 0xF8, 0xBC, 0xE6, 0xE5, 0x63, 0xA4, 0x40, 0xF2,
            0x77, 0x03, 0x7D, 0x81, 0x2D, 0xEB, 0x33, 0xA0, 0xF4, 0xA1, 0x39, 0x45, 0xD8, 0x98, 0xC2, 0x96,
            0x4F, 0xE3, 0x42, 0xE2, 0xFE, 0x1A, 0x7F, 0x9B, 0x8E, 0xE7, 0xEB, 0x4A, 0x7C, 0x0F, 0x9E, 0x16,
            0x2B, 0xCE, 0x33, 0x57, 0x6B, 0x31, 0x5E, 0xCE, 0xCB, 0xB6, 0x40, 0x68, 0x37, 0xBF, 0x51, 0xF5
        ];
        byte[] a = Enumerable.Range(0x11, 32).Select(static x => (byte)x).ToArray();
        byte[] b = Enumerable.Range(0x41, 32).Select(static x => (byte)x).ToArray();
        byte[] seed = Enumerable.Range(0x80, 64).Select(static x => (byte)x).ToArray();
        Assert.True(NativeCryptoInterop.TryEcdh(a, generator, seed, out byte[] pubA, out _));
        Assert.True(NativeCryptoInterop.TryEcdh(b, generator, seed, out byte[] pubB, out _));
        Assert.True(NativeCryptoInterop.TryEcdh(a, pubB, seed, out _, out byte[] shareA));
        Assert.True(NativeCryptoInterop.TryEcdh(b, pubA, seed, out _, out byte[] shareB));
        Assert.Equal(shareA, shareB);
    }

    [NativeFact]
    public void EnergySubcommandsMatchOriginalBoundary()
    {
        NativeTestSupport.RequireNative();
        byte[] guid = Enumerable.Range(0, 16).Select(static x => (byte)x).ToArray();
        byte[] nine = NativeCryptoInterop.EnergySubcmd(123000, 1734096000, 456000, 100000001, guid, 9);
        byte[] fifteen = NativeCryptoInterop.EnergySubcmd(123000, 1734096000, 456000, 100000001, guid, 15);
        Assert.Equal(68, nine.Length);
        Assert.False(nine.AsSpan().SequenceEqual(fifteen));
    }

    [NativeFact]
    public void SelfCheckRunsAllCoreAndWrapperVectors()
    {
        NativeTestSupport.RequireNative();
        NativeSelfCheckResult result = NativeCryptoInterop.SelfCheck();
        Assert.True(result.Succeeded, result.Failure);
        Assert.True(result.CoreChecks > 0);
        Assert.Equal(NativeCryptoInterop.WebPAvailable
            ? NativeWebPCheck.Passed : NativeWebPCheck.Disabled, result.WebPCheck);
    }

    [NativeWebPFact]
    public void WebPVectorPassesWhenFeatureWasBuilt()
    {
        NativeTestSupport.RequireNative();
        NativeTestSupport.RequireWebP();
        NativeSelfCheckResult result = NativeCryptoInterop.SelfCheck(requireWebP: true);
        Assert.True(result.Succeeded, result.Failure);
        Assert.Equal(NativeWebPCheck.Passed, result.WebPCheck);
    }

    [NativeFact]
    public void WebPFeatureStateIsNeverReportedAsAFalseSuccess()
    {
        NativeTestSupport.RequireNative();
        byte[] webp =
        [
            (byte)'R', (byte)'I', (byte)'F', (byte)'F', 24, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P',
            (byte)'V', (byte)'P', (byte)'8', (byte)'L', 12, 0, 0, 0,
            0x2F, 0x00, 0x00, 0x00, 0x00, 0x28, 0x60, 0x81, 0x0A, 0xDC, 0xFF, 0x00
        ];
        bool decoded = NativeCryptoInterop.TryDecodeWebP(webp, out byte[]? bgra, out _, out _);
        if (NativeCryptoInterop.WebPAvailable)
        {
            Assert.True(decoded);
            Assert.NotNull(bgra);
        }
        else
        {
            Assert.False(decoded);
            Assert.Null(bgra);
            Assert.False(NativeCryptoInterop.SelfCheck(requireWebP: true).Succeeded);
        }
    }
}
