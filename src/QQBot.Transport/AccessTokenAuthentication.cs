using System.Security.Cryptography;
using System.Text;

namespace QQBot.Transport;

public sealed class AccessTokenAuthentication
{
    private readonly byte[] _expected;
    public AccessTokenAuthentication(string? token) => _expected = Encoding.UTF8.GetBytes(token ?? string.Empty);

    public bool IsAuthorized(string? supplied)
    {
        if (_expected.Length == 0) return true;
        if (string.IsNullOrEmpty(supplied)) return false;
        var actual = Encoding.UTF8.GetBytes(supplied);
        return CryptographicOperations.FixedTimeEquals(_expected, actual);
    }

    public bool HasToken => _expected.Length != 0;

    public static string? Extract(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.Length > 0) return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : header;
        if (context.Request.Query.TryGetValue("access_token", out var query)) return query.ToString();
        if (context.Request.HasFormContentType && context.Request.Form.TryGetValue("access_token", out var form)) return form.ToString();
        return null;
    }
}
