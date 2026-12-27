using System;
using System.Linq;

namespace QQBot.Protocol.Messaging
{
    public static class ImageAddress
    {
        public static bool IsValidUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (url.IndexOf("rkey=/", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            for (int i = 0; i < url.Length; i++)
            {
                if (url[i] < 0x20 || url[i] == 0x7F) return false;
            }
            Uri? parsed;
            return Uri.TryCreate(url, UriKind.Absolute, out parsed) && (parsed.Scheme == "https" || parsed.Scheme == "http");
        }

        public static bool IsNtDownloadUrl(string url)
        {
            Uri? uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                uri.Host.Equals("multimedia.nt.qq.com.cn", StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath == "/download";
        }

        public static string NormalizeCacheKey(string url)
        {
            int qIdx = url.IndexOf('?');
            if (qIdx < 0) return url;
            string basePart = url.Substring(0, qIdx);
            var kept = url.Substring(qIdx + 1)
                .Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !s.StartsWith("rkey=", StringComparison.OrdinalIgnoreCase) &&
                            !s.StartsWith("rf=", StringComparison.OrdinalIgnoreCase));
            string query = string.Join("&", kept);
            return query.Length == 0 ? basePart : basePart + "?" + query;
        }
    }
}
