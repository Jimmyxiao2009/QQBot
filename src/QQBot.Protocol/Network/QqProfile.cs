using System.Text;

namespace QQBot.Protocol.Network;

/// <summary>The fixed QQ Lite 9.0.1 wire profile used by the upstream implementation.</summary>
public static class QqProfile
{
    public const uint SubAppId = 537214131;
    public const uint MiscBitmap = 150470524;
    public const uint MainSigmap = 34869472;
    public const uint SsoVersion = 18;
    public const uint BuildTime = 1648001696;
    public const string ApkId = "com.tencent.qqlite";
    public const string Version = "9.0.1";
    public const string SdkVersion = "6.0.0.2498";
    public const uint DeviceType = 111;

    public static readonly byte[] ApkSignature =
    [
        0xA6, 0xB7, 0x45, 0xBF, 0x24, 0xA2, 0xC2, 0x77,
        0x52, 0x77, 0x16, 0xF6, 0xF3, 0x6E, 0xB6, 0x8D
    ];

    public static string DeviceIdHex(byte[] guid)
    {
        ArgumentNullException.ThrowIfNull(guid);
        if (guid.Length != 16)
            throw new ArgumentException("Device GUID must contain exactly 16 bytes.", nameof(guid));
        return Convert.ToHexStringLower(guid);
    }
}

internal static class ProtocolAscii
{
    public static byte[] Bytes(string value) => Encoding.ASCII.GetBytes(value ?? string.Empty);
    public static string GetString(byte[] value) => Encoding.ASCII.GetString(value ?? []);
}
