using System.Text.Json;
using System.Text.RegularExpressions;

namespace QQBot.Desktop.Services;

/// <summary>Defense in depth for clipboard/export. Host must also redact before serialization.</summary>
public static partial class Redaction
{
    [GeneratedRegex(@"(?i)(""?(?:token|access_token|password|secret|cookie|authorization|signature|sig)""?\s*[:=]\s*)""[^""]*""")]
    private static partial Regex JsonSecretRegex();

    [GeneratedRegex(@"(?i)(Bearer\s+)[A-Za-z0-9._~+/=-]+")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"[A-Za-z0-9+/=]{48,}")]
    private static partial Regex LongTokenRegex();

    public static string Text(string value)
        => LongTokenRegex().Replace(BearerRegex().Replace(JsonSecretRegex().Replace(value, "$1\"<redacted>\""), "$1<redacted>"), "<redacted>");

    public static string Json(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return JsonSerializer.Serialize(RedactElement(document.RootElement));
        }
        catch (JsonException)
        {
            return Text(value);
        }
    }

    private static object? RedactElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(
            p => p.Name,
            p => IsSensitive(p.Name) ? "<redacted>" : RedactElement(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Select(RedactElement).ToArray(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.Clone(),
        _ => null,
    };

    private static bool IsSensitive(string name)
    {
        var normalized = name.Replace("_", "").Replace("-", "").ToLowerInvariant();
        return normalized is "token" or "accesstoken" or "password" or "secret" or "cookie" or "authorization"
            or "signature" or "sig" or "qrcodeurl" or "qrurl" or "credential" or "credentials";
    }
}
