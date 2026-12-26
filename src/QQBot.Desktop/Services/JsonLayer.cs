using System.Text.Json;

namespace QQBot.Desktop.Services;

public static class JsonLayer
{
    public static JsonElement Property(JsonElement element, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().FirstOrDefault().Clone();
        foreach (var name in names)
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)) return value;
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(ToCamel(name), out var camel)) return camel;
        }
        return default;
    }

    public static string String(JsonElement element, params string[] names)
    {
        var value = Property(element, names);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => string.Empty,
        };
    }

    public static int Int(JsonElement element, int fallback, params string[] names)
        => int.TryParse(String(element, names), out var result) ? result : fallback;

    public static bool Bool(JsonElement element, bool fallback, params string[] names)
        => bool.TryParse(String(element, names), out var result) ? result : fallback;

    public static JsonElement[] Items(JsonElement element, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Select(x => x.Clone()).ToArray();
        var value = Property(element, names);
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(x => x.Clone()).ToArray() : [];
    }

    public static string Pretty(JsonElement element) => element.ValueKind == JsonValueKind.Undefined
        ? string.Empty : JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });

    public static string ToCamel(string name) => string.IsNullOrEmpty(name) || char.IsLower(name[0])
        ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
