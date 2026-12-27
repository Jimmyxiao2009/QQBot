using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using QQBot.OneBot.Messages;
using QQBot.OneBot.Operations;

namespace QQBot.OneBot.Api;

public sealed class ApiValidationException : Exception
{
    public int Retcode { get; }
    public ApiValidationException(int retcode, string message, Exception? innerException = null) : base(message, innerException)
    {
        if (retcode == OneBotRetCodes.Success) throw new ArgumentOutOfRangeException(nameof(retcode));
        Retcode = retcode;
    }
}

public sealed record ValidatedApiCall(
    ApiDefinition Definition,
    JsonElement NormalizedParams,
    IReadOnlyDictionary<string, JsonElement> Resources,
    OneBotSendMessageParameters? SendMessage = null);

/// <summary>Syntax and implementation policy checks only. DNS resolution, redirects, downloads and byte limits belong to Host resource services.</summary>
public static class OneBotResourcePolicy
{
    public static void ValidateFileReference(string value, string fieldName = "file")
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32 * 1024 * 1024 || value.Contains('\0'))
            throw Invalid($"'{fieldName}' must be a non-empty bounded file reference.");
        if (value.StartsWith("base64://", StringComparison.OrdinalIgnoreCase))
        {
            var payload = value[9..];
            if (payload.Length == 0 || payload.Length % 4 != 0 || !IsBase64(payload))
                throw Invalid($"'{fieldName}' contains an invalid Base64 payload.");
            return;
        }
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (value.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c)) || value.Contains('\\'))
                throw ResourceRejected($"'{fieldName}' URL contains disallowed whitespace, control, or backslash characters.");
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw ResourceRejected($"'{fieldName}' only permits HTTPS resource URLs.");
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) || uri.Port != 443)
                throw ResourceRejected($"'{fieldName}' URL must not contain userinfo, a fragment, or a non-443 port.");
            var host = uri.Host.Trim('[', ']');
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("metadata.google.internal", StringComparison.OrdinalIgnoreCase))
                throw ResourceRejected($"'{fieldName}' targets a disallowed local host.");
            if (IPAddress.TryParse(host, out var address) && IsDisallowedAddress(address))
                throw ResourceRejected($"'{fieldName}' targets a non-public IP address.");
            return;
        }
        if (value.StartsWith('/') || value.StartsWith('\\') || value.Contains('/') || value.Contains('\\') ||
            value.Contains(':') || value is "." or "..")
            throw ResourceRejected($"'{fieldName}' must be a received file name, HTTPS URL, or base64:// data; filesystem paths are not accepted.");
    }

    public static void ValidateDomain(string domain)
    {
        if (domain.Length == 0) return;
        if (domain.Length > 253 || domain.Any(char.IsWhiteSpace) || domain.Contains("://", StringComparison.Ordinal))
            throw Invalid("'domain' must be a DNS domain without scheme, port, or path.");
        if (Uri.TryCreate("https://" + domain, UriKind.Absolute, out var uri) && uri.Host == domain && uri.AbsolutePath == "/")
            return;
        throw Invalid("'domain' must be a valid DNS domain.");
    }

    private static bool IsBase64(string value)
    {
        foreach (var c in value)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return false;
        var padding = value.Length - value.TrimEnd('=').Length;
        return padding <= 2;
    }

    private static bool IsDisallowedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4()!;
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] is 0 or 10 or 127 or 224 or >= 240) return true;
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2) return true;
            if (bytes[0] == 198 && (bytes[1] is 18 or 19 or 51)) return true;
            if (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113) return true;
        }
        else
        {
            if (address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal || address.IsIPv6Multicast ||
                address.IsIPv6SiteLocal || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)) return true;
            var bytes = address.GetAddressBytes();
            // Only global unicast 2000::/3 is accepted. Documentation, Teredo, 6to4,
            // ORCHID and NAT64 literals can conceal non-public destinations and remain blocked.
            if ((bytes[0] & 0xe0) != 0x20) return true;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8) return true;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2..4].All(b => b == 0)) return true;
            if (bytes[0] == 0x20 && bytes[1] == 0x02) return true;
            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b) return true;
        }
        return false;
    }

    private static ApiValidationException Invalid(string message) => new(OneBotRetCodes.InvalidRequest, message);
    private static ApiValidationException ResourceRejected(string message) => new(OneBotRetCodes.ResourcePolicyRejected, message);
}

public static class OneBotApiValidator
{
    private static readonly Regex CanonicalInteger = new("^-?(?:0|[1-9][0-9]*)$", RegexOptions.CultureInvariant);

    public static ValidatedApiCall Validate(ApiDefinition definition, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object)
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "API params must be a JSON object.");
        EnsureJsonBudget(parameters);
        var rules = definition.Parameters;
        var accepted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            accepted.Add(rule.Name);
            if (rule.Aliases is not null) foreach (var alias in rule.Aliases) accepted.Add(alias);
        }
        foreach (var property in parameters.EnumerateObject())
            if (!accepted.Contains(property.Name))
                throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Unknown parameter '{property.Name}' for action '{definition.Action}'.");

        var normalized = new JsonObject();
        var resources = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        OneBotSendMessageParameters? sendMessage = null;
        foreach (var rule in rules)
        {
            var found = parameters.TryGetProperty(rule.Name, out var canonical);
            JsonElement value;
            if (!found && rule.Aliases is not null)
            {
                foreach (var alias in rule.Aliases)
                    if (parameters.TryGetProperty(alias, out var aliased)) { value = aliased; found = true; break; }
            }
            if (!found)
            {
                if (rule.Required)
                    throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Missing required parameter '{rule.Name}'.");
                if (rule.DefaultJson is null) continue;
                value = JsonElement.Parse(rule.DefaultJson!);
            }
            else value = canonical;
            value = CoerceRuleValue(rule, value);
            ValidateRule(rule, value, definition.Action);
            var cloned = value.Clone();
            if (rule.IsResource)
            {
                OneBotResourcePolicy.ValidateFileReference(cloned.GetString()!, rule.Name);
                resources[rule.Name] = cloned;
            }
            if (rule.Kind == ApiParameterKind.Message)
            {
                var autoEscape = GetAutoEscape(parameters);
                var segments = ReadMessage(cloned, autoEscape);
                foreach (var resource in CollectMediaResources(segments)) resources["message." + resource.Key] = resource.Value;
                normalized["auto_escape"] = autoEscape;
                if (definition.Action is "send_private_msg" or "send_group_msg" or "send_msg")
                {
                    var messageType = definition.Action switch
                    {
                        "send_private_msg" => "private",
                        "send_group_msg" => "group",
                        _ => InferMessageType(parameters)
                    };
                    sendMessage = new OneBotSendMessageParameters
                    {
                        MessageType = messageType,
                        UserId = normalized["user_id"]?.GetValue<long>(),
                        GroupId = normalized["group_id"]?.GetValue<long>(),
                        Message = cloned,
                        AutoEscape = autoEscape,
                        Segments = segments
                    };
                }
            }
            normalized[rule.Name] = JsonNode.Parse(cloned.GetRawText());
        }
        if (definition.Action == "send_msg") ValidateSendMsgIds(parameters, sendMessage!);
        if (definition.Action == "set_group_anonymous_ban")
        {
            var anonymousChoice = ValidateAnonymousChoice(parameters);
            if (anonymousChoice.Anonymous.HasValue)
            {
                normalized.Remove("anonymous_flag");
                normalized.Remove("flag");
            }
        }
        if (definition.Action == "set_group_special_title" && normalized["duration"]?.GetValue<int>() == 0)
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "'duration' must be -1 or a positive number of seconds.");
        if (definition.Action is "get_cookies" or "get_credentials")
            OneBotResourcePolicy.ValidateDomain(GetString(parameters, "domain") ?? string.Empty);
        return new ValidatedApiCall(definition, JsonSerializer.SerializeToElement(normalized), resources, sendMessage);
    }

    private static JsonElement CoerceRuleValue(ApiParameterRule rule, JsonElement value)
    {
        // HTTP JSON clients may encode scalar number/boolean parameters as strings.
        // String, message, object and array semantics are never guessed or generalized.
        if (value.ValueKind != JsonValueKind.String) return value;
        var text = value.GetString()!;
        return rule.Kind switch
        {
            ApiParameterKind.Int64 => ParseIntegerString(text, rule.Name, useInt32: false),
            ApiParameterKind.Int32 => ParseIntegerString(text, rule.Name, useInt32: true),
            ApiParameterKind.Boolean => ParseBooleanString(text, rule.Name),
            _ => value
        };
    }

    private static JsonElement ParseIntegerString(string text, string fieldName, bool useInt32)
    {
        if (text == "-0" || !CanonicalInteger.IsMatch(text))
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Parameter '{fieldName}' must be a canonical decimal integer.");
        if (useInt32)
        {
            if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Parameter '{fieldName}' is outside the Int32 range.");
            return JsonSerializer.SerializeToElement(number);
        }
        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number64))
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Parameter '{fieldName}' is outside the Int64 range.");
        return JsonSerializer.SerializeToElement(number64);
    }

    private static JsonElement ParseBooleanString(string text, string fieldName) => text switch
    {
        "true" or "1" => JsonSerializer.SerializeToElement(true),
        "false" or "0" => JsonSerializer.SerializeToElement(false),
        _ => throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"Parameter '{fieldName}' must be 'true', 'false', '1', or '0'.")
    };

    private static void ValidateRule(ApiParameterRule rule, JsonElement value, string action)
    {
        var valid = rule.Kind switch
        {
            ApiParameterKind.Int64 => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number64) &&
                                      (!rule.Minimum.HasValue || number64 >= rule.Minimum) && (!rule.Maximum.HasValue || number64 <= rule.Maximum),
            ApiParameterKind.Int32 => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number32) &&
                                      (!rule.Minimum.HasValue || number32 >= rule.Minimum) && (!rule.Maximum.HasValue || number32 <= rule.Maximum),
            ApiParameterKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            ApiParameterKind.String => value.ValueKind == JsonValueKind.String && ValidateString(rule, value.GetString()!),
            ApiParameterKind.Message => true,
            ApiParameterKind.Object => value.ValueKind == JsonValueKind.Object && ValidateAnonymous(value),
            _ => false
        };
        if (!valid) throw new ApiValidationException(OneBotRetCodes.InvalidRequest,
            $"Parameter '{rule.Name}' for action '{action}' has an invalid type or value.");
    }

    private static bool ValidateString(ApiParameterRule rule, string value) =>
        (!rule.MaximumLength.HasValue || value.Length <= rule.MaximumLength) &&
        (!rule.NonEmpty || value.Length > 0) &&
        (rule.AllowedValues is null || rule.AllowedValues.Contains(value, StringComparer.Ordinal));

    private static bool ValidateAnonymous(JsonElement value)
    {
        if (value.TryGetProperty("id", out var id) && (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out _))) return false;
        if (value.TryGetProperty("name", out var name) && name.ValueKind != JsonValueKind.String) return false;
        if (value.TryGetProperty("flag", out var flag) && flag.ValueKind != JsonValueKind.String) return false;
        return true;
    }

    private static bool GetAutoEscape(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("auto_escape", out var value)) return false;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        if (value.ValueKind == JsonValueKind.String) return ParseBooleanString(value.GetString()!, "auto_escape").GetBoolean();
        throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "'auto_escape' must be a boolean.");
    }

    private static IReadOnlyList<MessageSegment> ReadMessage(JsonElement message, bool autoEscape)
    {
        try
        {
            if (message.ValueKind == JsonValueKind.String)
                return autoEscape ? new[] { MessageSegment.Text(message.GetString()!) } : CqCodec.Parse(message.GetString()!);
            return CqCodec.ParseArray(message);
        }
        catch (CqCodecException exception)
        {
            throw new ApiValidationException(exception.ErrorCode, "Invalid message: " + exception.Message, exception);
        }
    }

    private static Dictionary<string, JsonElement> CollectMediaResources(IEnumerable<MessageSegment> segments)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void Visit(IEnumerable<MessageSegment> items, string prefix)
        {
            var index = 0;
            foreach (var segment in items)
            {
                var key = prefix + index++.ToString(CultureInfo.InvariantCulture);
                if (segment.Type is "image" or "record" or "video")
                {
                    var file = segment.GetString("file");
                    if (file is null) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, $"'{segment.Type}' segment requires a string 'file'.");
                    OneBotResourcePolicy.ValidateFileReference(file, segment.Type + ".file");
                    result[key + ".file"] = JsonSerializer.SerializeToElement(file);
                }
                if (segment.Type == "node" && segment.GetData("content") is { ValueKind: JsonValueKind.Array } content)
                    Visit(CqCodec.ParseArray(content), key + ".content.");
                else if (segment.Type == "node" && segment.GetString("content") is { } nestedCq)
                {
                    try { Visit(CqCodec.Parse(nestedCq), key + ".content-string."); }
                    catch (CqCodecException exception)
                    {
                        throw new ApiValidationException(exception.ErrorCode, "Invalid nested node content: " + exception.Message, exception);
                    }
                }
            }
        }
        Visit(segments, string.Empty);
        return result;
    }

    private static string InferMessageType(JsonElement parameters)
    {
        var hasUser = parameters.TryGetProperty("user_id", out _);
        var hasGroup = parameters.TryGetProperty("group_id", out _);
        if (parameters.TryGetProperty("message_type", out var explicitType))
        {
            if (explicitType.ValueKind != JsonValueKind.String) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "'message_type' must be a string.");
            var type = explicitType.GetString();
            if (type is not ("private" or "group")) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "'message_type' must be 'private' or 'group'.");
            if (type == "private" && !hasUser) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Private messages require user_id.");
            if (type == "group" && !hasGroup) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Group messages require group_id.");
            if (type == "private" && hasGroup || type == "group" && hasUser)
                throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "Do not mix user_id and group_id when message_type is explicit.");
            return type!;
        }
        if (hasUser ^ hasGroup) return hasUser ? "private" : "group";
        throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "send_msg requires exactly one of user_id or group_id when message_type is omitted.");
    }

    private static void ValidateSendMsgIds(JsonElement parameters, OneBotSendMessageParameters message)
    {
        if (message.MessageType == "private" && !message.UserId.HasValue || message.MessageType == "group" && !message.GroupId.HasValue)
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "The destination ID does not match message_type.");
    }

    private static (JsonElement? Anonymous, string? Flag) ValidateAnonymousChoice(JsonElement parameters)
    {
        JsonElement? anonymous = null;
        string? flag = null;
        if (parameters.TryGetProperty("anonymous", out var anonymousValue))
        {
            anonymous = anonymousValue;
            if (parameters.TryGetProperty("anonymous_flag", out _) || parameters.TryGetProperty("flag", out _)) return (null, null);
        }
        if (parameters.TryGetProperty("anonymous_flag", out var canonical)) flag = canonical.GetString();
        else if (parameters.TryGetProperty("flag", out var alias)) flag = alias.GetString();
        if (anonymous is null && string.IsNullOrEmpty(flag))
            throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "set_group_anonymous_ban requires anonymous or anonymous_flag/flag.");
        return (anonymous, flag);
    }

    private static string? GetString(JsonElement parameters, string name) =>
        parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void EnsureJsonBudget(JsonElement value)
    {
        var count = 0;
        void Visit(JsonElement element, int depth)
        {
            if (depth > 64 || ++count > 100000) throw new ApiValidationException(OneBotRetCodes.InvalidRequest, "JSON parameter nesting or size exceeds the implementation limit.");
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject()) Visit(property.Value, depth + 1);
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) Visit(item, depth + 1);
        }
        Visit(value, 0);
    }
}
