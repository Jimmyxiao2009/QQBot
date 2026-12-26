namespace QQBot.Protocol.Messaging;

/// <summary>Pure URL transforms only: performs no I/O, sends no credentials and follows no redirects.</summary>
public static class ImageUrl
{
    public static string? NormalizeRKeyValue(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey)) return null;
        string s = rawKey.Trim();
        int idx = s.IndexOf("rkey=", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) s = s.Substring(idx + 5);
        int amp = s.IndexOf('&');
        if (amp >= 0) s = s.Substring(0, amp);
        return s;
    }

    public static string StripQueryParam(string url, string paramName)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(paramName);
        int qIdx = url.IndexOf('?');
        if (qIdx < 0) return url;
        string basePart = url[..qIdx];
        var kept = new List<string>();
        foreach (var seg in url[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            if (!seg.StartsWith(paramName + "=", StringComparison.OrdinalIgnoreCase)) kept.Add(seg);
        return kept.Count > 0 ? basePart + "?" + string.Join("&", kept) : basePart;
    }

    public static string RefreshNtImageUrl(string url, string? rkey)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (string.IsNullOrEmpty(rkey)) return url;
        return AppendQuery(StripQueryParam(url, "rkey"), "rkey=" + rkey);
    }

    public static string AppendQuery(string? url, string? extra)
    {
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(extra)) return url ?? string.Empty;
        string cleaned = extra.TrimStart('?', '&');
        return string.IsNullOrEmpty(cleaned) ? url : url + (url.IndexOf('?') >= 0 ? "&" : "?") + cleaned;
    }

    public static string AppendPathOrQuery(string? url, string? suffix)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(suffix)) return url ?? string.Empty;
        string s = suffix.Trim();
        if (s.StartsWith("/", StringComparison.Ordinal)) return url.TrimEnd('/') + s;
        if (s.StartsWith("?", StringComparison.Ordinal) || s.StartsWith("&", StringComparison.Ordinal))
            return AppendQuery(url, s.Substring(1));
        return AppendQuery(url, s);
    }
}
