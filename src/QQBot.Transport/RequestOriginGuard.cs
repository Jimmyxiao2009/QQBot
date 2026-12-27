using System.Net;
using Microsoft.AspNetCore.Http;

namespace QQBot.Transport;

internal static class RequestOriginGuard
{
    public static bool IsAllowed(HttpContext context, Uri endpoint)
    {
        if (context.Request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSite))
        {
            var site = fetchSite.ToString();
            if (!site.Equals("same-origin", StringComparison.OrdinalIgnoreCase) &&
                !site.Equals("none", StringComparison.OrdinalIgnoreCase)) return false;
        }
        var host = context.Request.Host.Host;
        var port = context.Request.Host.Port ?? endpoint.Port;
        var endpointIsAny = endpoint.Host is "0.0.0.0" or "::" or "*";
        var endpointIsLoopback = endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(endpoint.Host, out var endpointAddress) && IPAddress.IsLoopback(endpointAddress);
        var requestIsLoopback = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host, out var requestAddress) && IPAddress.IsLoopback(requestAddress);
        if (!endpointIsAny && !(endpointIsLoopback && requestIsLoopback) &&
            !string.Equals(host, endpoint.Host, StringComparison.OrdinalIgnoreCase)) return false;
        if (!endpointIsAny && port != endpoint.Port) return false;

        if (!context.Request.Headers.TryGetValue("Origin", out var values) || values.Count == 0) return true;
        var origin = values.ToString();
        if (string.IsNullOrWhiteSpace(origin) || origin == "null") return false;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/") return false;
        return string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase) && uri.Port == port;
    }
}
