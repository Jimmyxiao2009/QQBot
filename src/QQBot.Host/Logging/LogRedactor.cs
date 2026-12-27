using System.Text;
using System.Text.RegularExpressions;
using QQBot.Core.Logging;

namespace QQBot.Host.Logging;

/// <summary>Bounded structured logs with credential, cookie, token and sensitive query redaction.</summary>
public sealed partial class LogRedactor : ILogRedactor
{
    [GeneratedRegex(@"(?i)(token|access[_-]?token|authorization|password|passwd|secret|skey|d2|tgt|pskey|sig|session[_-]?key|cookie)\s*([=:]\s*)([^;\s&,]+)")]
    private static partial Regex SensitivePair();
    [GeneratedRegex(@"(?i)(https?://[^\s""<>]+)")]
    private static partial Regex Url();
    [GeneratedRegex(@"(?i)Bearer\s+[A-Za-z0-9._~+/=-]+")]
    private static partial Regex Bearer();

    public string Redact(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Length > 32768) value = value[..32768] + "[truncated]";
        value = Bearer().Replace(value, "Bearer [redacted]");
        value = SensitivePair().Replace(value, "$1$2[redacted]");
        return Url().Replace(value, match => RedactUrl(match.Groups[1].Value));
    }

    public string RedactUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return "[invalid-url]";
        var builder = new UriBuilder(uri)
        {
            UserName = "",
            Password = "",
            Fragment = "",
            Query = RedactQuery(uri.Query)
        };
        return builder.Uri.AbsoluteUri;
    }

    private static string RedactQuery(string query)
    {
        if (string.IsNullOrEmpty(query)) return query;
        var parts = query.TrimStart('?').Split('&');
        for (var i = 0; i < parts.Length; i++)
        {
            var separator = parts[i].IndexOf('=');
            if (separator < 0) continue;
            var name = parts[i][..separator];
            if (name.Contains("token", StringComparison.OrdinalIgnoreCase) || name.Contains("key", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("sig", StringComparison.OrdinalIgnoreCase) || name.Contains("cookie", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("uin", StringComparison.OrdinalIgnoreCase) || name.Equals("qq", StringComparison.OrdinalIgnoreCase))
                parts[i] = name + "=[redacted]";
        }
        return string.Join('&', parts);
    }
}
