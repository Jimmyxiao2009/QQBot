using System.Text;
using System.Text.Json;
using QQBot.OneBot.Api;

namespace QQBot.OneBot;

public static class OneBotRequestParser
{
    public const int MaximumRequestBytes = 8 * 1024 * 1024;

    public static OneBotRequest Parse(string json, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (json is null) throw new ArgumentNullException(nameof(json));
        if (Encoding.UTF8.GetByteCount(json) > MaximumRequestBytes)
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Request exceeds the size limit.");
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException exception) { throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Malformed JSON request.", exception); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "OneBot request must be a JSON object.");
            RejectDuplicateNames(root);
            foreach (var property in root.EnumerateObject())
                if (property.Name is not ("action" or "params" or "echo"))
                    throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Unknown request field '{property.Name}'.");
            if (!root.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(action.GetString()))
                throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Request requires a non-empty string 'action'.");
            var hasEcho = root.TryGetProperty("echo", out var echo);
            JsonElement parameters = JsonElement.Parse("{}");
            if (root.TryGetProperty("params", out var supplied)) parameters = supplied.Clone();
            return new OneBotRequest
            {
                Action = action.GetString()!,
                Params = parameters,
                Echo = hasEcho ? echo.Clone() : null,
                HasEcho = hasEcho,
                CancellationToken = cancellationToken
            };
        }
    }

    private static void RejectDuplicateNames(JsonElement element)
    {
        var count = 0;
        void Visit(JsonElement value)
        {
            if (++count > 100000) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Request JSON is too complex.");
            if (value.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                        throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Duplicate JSON field '{property.Name}'.");
                    Visit(property.Value);
                }
            }
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Visit(item);
        }
        Visit(element);
    }
}
