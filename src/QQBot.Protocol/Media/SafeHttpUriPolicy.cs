using System.Globalization;
using System.Net;

namespace QQBot.Protocol.Media;

/// <summary>Strict HTTPS/public-address policy. Credentials are intentionally not part of this API.</summary>
public sealed class SafeHttpUriPolicy
{
    private static readonly SafeHttpUriPolicy ImagePolicy = new(new[]
    {
        "qq.com", "qpic.cn", "qlogo.cn", "qqgdt.com", "qq.cn",
        "gchat.qpic.cn", "multimedia.nt.qq.com.cn", "c2cpicdw.qpic.cn",
        "gxh.vip.qq.com", "vip.qq.com"
    });

    private readonly HashSet<string> _allowedHosts;

    public SafeHttpUriPolicy(IEnumerable<string> allowedHosts, bool allowHttp = false)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);
        _allowedHosts = allowedHosts
            .Select(NormalizeHost)
            .Where(static host => host.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_allowedHosts.Count == 0)
            throw new ArgumentException("At least one allowed media host is required.", nameof(allowedHosts));
        AllowHttp = allowHttp;
    }

    public bool AllowHttp { get; }

    internal static bool IsSafeHttpUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        try
        {
            ImagePolicy.Validate(uri);
            return true;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            return false;
        }
    }

    public Uri Validate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri) throw new UriFormatException("Media URL must be absolute.");
        if (uri.Scheme != Uri.UriSchemeHttps && !(AllowHttp && uri.Scheme == Uri.UriSchemeHttp))
            throw new UriFormatException("Only permitted HTTP(S) media URLs are accepted.");
        if ((uri.Scheme == Uri.UriSchemeHttps && uri.Port != 443) ||
            (uri.Scheme == Uri.UriSchemeHttp && uri.Port != 80))
            throw new UriFormatException("Media URL uses a non-standard port.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new UriFormatException("Media URL must not contain user information.");
        string host = NormalizeHost(uri.DnsSafeHost);
        if (string.IsNullOrEmpty(host) || !IsAllowedHost(host))
            throw new UriFormatException("Media URL host is not in the allowlist.");
        if (IPAddress.TryParse(host, out IPAddress? address) && !IsPublicAddress(address))
            throw new UriFormatException("Media URL must not target a non-public address.");
        return uri;
    }

    public bool IsAllowedHost(string host)
    {
        string normalized = NormalizeHost(host);
        return _allowedHosts.Contains(normalized) ||
               _allowedHosts.Any(allowed => !IPAddress.TryParse(allowed, out _) &&
                                            normalized.EndsWith("." + allowed, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] bytes = address.GetAddressBytes();
        if (IPAddress.IsLoopback(address) || address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
            (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast))
            return false;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return bytes[0] != 0 && bytes[0] != 10 && bytes[0] != 127 &&
                   !(bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) &&
                   !(bytes[0] == 169 && bytes[1] == 254) &&
                   !(bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) &&
                   !(bytes[0] == 192 && bytes[1] == 168) &&
                   !(bytes[0] >= 224);
        }
        return !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal && !address.IsIPv6Multicast &&
               !address.Equals(IPAddress.IPv6Any) &&
               (bytes[0] & 0xFE) != 0xFC;
    }

    private static string NormalizeHost(string host)
    {
        string value = (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (value.StartsWith('[') && value.EndsWith(']')) value = value[1..^1];
        if (IPAddress.TryParse(value, out _)) return value;
        return new IdnMapping().GetAscii(value);
    }
}
