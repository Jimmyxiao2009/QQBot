using System.Text.Json;

namespace QQBot.Sdk;

internal static class OneBotJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
