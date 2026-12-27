using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using QQBot.Core.Identity;

namespace QQBot.Host.Configuration;

public static class ConfigurationLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        Converters = { new StrictEnumConverter() }
    };

    public static HostConfiguration Load(string? path = null)
    {
        path ??= Environment.GetEnvironmentVariable("QQBOT_CONFIG") ?? "config.json";
        path = Path.GetFullPath(path);
        var config = File.Exists(path)
            ? DeserializeStrict(File.ReadAllText(path))
            : new HostConfiguration();
        Validate(config);
        ApplyEnvironment(config);
        NormalizePaths(config, Path.GetDirectoryName(path)!);
        Validate(config);
        return config;
    }

    public static HostConfiguration Parse(string json)
    {
        var config = DeserializeStrict(json);
        Validate(config);
        return config;
    }

    private static HostConfiguration DeserializeStrict(string json)
    {
        if (json.Length > 1024 * 1024) throw new ConfigurationException("Configuration exceeds 1 MiB.");
        using var document = JsonDocument.Parse(json);
        RejectDuplicateProperties(document.RootElement);
        return JsonSerializer.Deserialize<HostConfiguration>(json, Options) ?? throw new ConfigurationException("Configuration must be a JSON object.");
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new ConfigurationException($"Duplicate JSON property '{property.Name}'.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }

    public static void Validate(HostConfiguration c)
    {
        if (c.Management is null || c.Security is null || c.Resources is null || c.Logging is null || c.Accounts is null || c.Connections is null)
            throw new ConfigurationException("Configuration sections and lists cannot be null.");
        if (c.Version != 1) throw new ConfigurationException($"Unsupported configuration version {c.Version}; expected 1.");
        RequireId(c.Management.Listen, "management.listen");
        if (!ManagementEndpoint.TryParseLocalManagement(c.Management.Listen, out _, out var error)) throw new ConfigurationException(error);
        if (OperatingSystem.IsWindows() && !c.Management.Listen.StartsWith("tcp:", StringComparison.Ordinal))
            throw new ConfigurationException("Windows management supports loopback TCP only.");
        RequireId(c.Management.TokenFile, "management.tokenFile");
        Range(c.Management.MaxFrameBytes, 1024, 16 * 1024 * 1024, "management.maxFrameBytes");
        Range(c.Management.IdleTimeoutSeconds, 5, 3600, "management.idleTimeoutSeconds");
        Range(c.Management.MaxClients, 1, 256, "management.maxClients");
        if (string.IsNullOrWhiteSpace(c.Security.CredentialStore)) throw new ConfigurationException("security.credentialStore cannot be empty.");
        if (!OperatingSystem.IsWindows() && c.Security.CredentialStore.Equals("plaintext", StringComparison.OrdinalIgnoreCase))
            throw new ConfigurationException("Plaintext credential storage is prohibited. Use platform, linux-keyfile, or secret-service.");
        if (!new[] { "platform", "linux-keyfile", "secret-service" }.Contains(c.Security.CredentialStore, StringComparer.OrdinalIgnoreCase))
            throw new ConfigurationException("security.credentialStore must be platform, linux-keyfile, or secret-service.");
        Range(c.Resources.MaxBytes, 1, 256 * 1024 * 1024, "resources.maxBytes");
        Range(c.Resources.TimeoutSeconds, 1, 300, "resources.timeoutSeconds");
        Range(c.Resources.MaxRedirects, 0, 10, "resources.maxRedirects");
        if (c.Resources.AllowedRoots is null) throw new ConfigurationException("resources.allowedRoots cannot be null.");
        foreach (var root in c.Resources.AllowedRoots) RequireId(root, "resources.allowedRoots entry");
        if (c.Logging.RetainedFiles is < 1 or > 100) throw new ConfigurationException("logging.retainedFiles must be 1..100.");
        Range(c.Logging.MaxFileBytes, 4096, 128 * 1024 * 1024, "logging.maxFileBytes");
        RequireId(c.Logging.Directory, "logging.directory");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in c.Accounts)
        {
            if (a is null) throw new ConfigurationException("Account entries cannot be null.");
            RequireId(a.Id, "account.id");
            if (!AccountId.TryParse(a.Id, out _)) throw new ConfigurationException($"Invalid account id '{a.Id}'.");
            if (!ids.Add(a.Id)) throw new ConfigurationException($"Duplicate account id '{a.Id}'.");
            if (a.DisplayName is null || a.DisplayName.Length > 200) throw new ConfigurationException("account.displayName is invalid or too long.");
            if (a.Reconnect is null) throw new ConfigurationException("account.reconnect cannot be null.");
            ValidateReconnect(a.Reconnect);
        }
        ids.Clear();
        foreach (var connection in c.Connections)
        {
            if (connection is null) throw new ConfigurationException("Connection entries cannot be null.");
            RequireId(connection.Id, "connection.id");
            if (!ids.Add(connection.Id)) throw new ConfigurationException($"Duplicate connection id '{connection.Id}'.");
            if (!AccountId.TryParse(connection.AccountId, out _) || !c.Accounts.Any(a => a.Id == connection.AccountId)) throw new ConfigurationException($"Connection '{connection.Id}' references unknown account '{connection.AccountId}'.");
            if (!string.Equals(connection.Kind, "onebot", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(connection.Kind, "qqwp", StringComparison.OrdinalIgnoreCase))
                throw new ConfigurationException($"Connection '{connection.Id}' has unsupported kind '{connection.Kind}'.");
            if (connection.Kind.Equals("onebot", StringComparison.OrdinalIgnoreCase))
            {
                if (connection.OneBot is null) throw new ConfigurationException($"Connection '{connection.Id}' requires oneBot settings.");
                if (connection.OneBot.ReverseWebSockets is null || connection.OneBot.HttpPost is null)
                    throw new ConfigurationException("oneBot.reverseWebSockets and oneBot.httpPost cannot be null.");
                connection.OneBot.Forward ??= new ForwardTransportConfiguration
                {
                    Listen = connection.OneBot.Listen,
                    AccessTokenFile = connection.OneBot.AccessTokenFile,
                    AllowRemote = connection.OneBot.AllowRemote,
                    MaxMessageBytes = connection.OneBot.MaxMessageBytes
                };
                connection.OneBot.Listen = connection.OneBot.Forward.Listen;
                connection.OneBot.AccessTokenFile = connection.OneBot.Forward.AccessTokenFile;
                connection.OneBot.AllowRemote = connection.OneBot.Forward.AllowRemote;
                connection.OneBot.MaxMessageBytes = connection.OneBot.Forward.MaxMessageBytes;
                Range(connection.OneBot.MaxMessageBytes, 1024, 16 * 1024 * 1024, "connection.oneBot.maxMessageBytes");
                if (!ManagementEndpoint.TryParseHttp(connection.OneBot.Listen, out var uri, out var bindError))
                    throw new ConfigurationException($"Connection '{connection.Id}': {bindError}");
                if (uri.Scheme != "https" && !ManagementEndpoint.IsLoopback(uri.Host) && !connection.OneBot.AllowRemote)
                    throw new ConfigurationException($"Connection '{connection.Id}': non-loopback HTTP listener requires oneBot.allowRemote=true and an access token file.");
                if ((uri.Scheme == "https" || !ManagementEndpoint.IsLoopback(uri.Host)) && string.IsNullOrWhiteSpace(connection.OneBot.AccessTokenFile))
                    throw new ConfigurationException($"Connection '{connection.Id}': public/HTTPS listeners require an accessTokenFile.");
                if (connection.OneBot.AllowRemote && string.IsNullOrWhiteSpace(connection.OneBot.AccessTokenFile))
                    throw new ConfigurationException($"Connection '{connection.Id}': allowRemote requires an accessTokenFile.");
                var targetIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var target in connection.OneBot.ReverseWebSockets.Concat<object>(connection.OneBot.HttpPost))
                {
                    if (target is null) throw new ConfigurationException("OneBot target entries cannot be null.");
                    string id, url;
                    ReconnectConfiguration retry;
                    if (target is ReverseWebSocketConfiguration ws)
                    {
                        id = ws.Id; url = ws.Url; retry = ws.Retry;
                        if (ws.Retry is null) throw new ConfigurationException($"Reverse WebSocket target '{id}' retry cannot be null.");
                        if (!new[] { "universal", "api", "events" }.Contains(ws.Mode, StringComparer.OrdinalIgnoreCase))
                            throw new ConfigurationException($"Reverse WebSocket target '{id}' mode must be universal, api, or events.");
                    }
                    else
                    {
                        var post = (HttpPostConfiguration)target;
                        id = post.Id; url = post.Url; retry = post.Retry;
                        if (post.Retry is null) throw new ConfigurationException($"HTTP POST target '{id}' retry cannot be null.");
                    }
                    RequireId(id, "oneBot target id");
                    if (!targetIds.Add(id)) throw new ConfigurationException($"Duplicate OneBot target id '{id}'.");
                    var expected = target is ReverseWebSocketConfiguration ? "ws" : "http";
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var targetUri) || !targetUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                        !targetUri.Scheme.StartsWith(expected, StringComparison.Ordinal))
                        throw new ConfigurationException($"OneBot target '{id}' has an invalid URL.");
                    if (!string.IsNullOrEmpty(targetUri.UserInfo) || !string.IsNullOrEmpty(targetUri.Query) || !string.IsNullOrEmpty(targetUri.Fragment))
                        throw new ConfigurationException($"OneBot target '{id}' cannot contain URL credentials, query, or fragment.");
                    if (target is ReverseWebSocketConfiguration && targetUri.Scheme is not ("ws" or "wss"))
                        throw new ConfigurationException($"Reverse WebSocket target '{id}' must use ws/wss.");
                    if (target is HttpPostConfiguration && targetUri.Scheme is not ("http" or "https"))
                        throw new ConfigurationException($"HTTP POST target '{id}' must use http/https.");
                    if (targetUri.Scheme is "ws" or "http" && !ManagementEndpoint.IsLoopback(targetUri.Host) &&
                        string.IsNullOrWhiteSpace(target is ReverseWebSocketConfiguration reverse ? reverse.AccessTokenFile : ((HttpPostConfiguration)target).AccessTokenFile))
                        throw new ConfigurationException($"Non-loopback cleartext OneBot target '{id}' requires an accessTokenFile.");
                    ValidateReconnect(retry);
                    if (target is HttpPostConfiguration && retry.MaxAttempts > 10)
                        throw new ConfigurationException($"HTTP POST target '{id}' retry.maxAttempts must be 0..10 (0 means no retry).");
                }
            }
            else
            {
                if (connection.Qqwp is null) throw new ConfigurationException($"Connection '{connection.Id}' requires qqwp settings.");
                if (!ManagementEndpoint.TryParseHostPort(connection.Qqwp.Gateway, out _)) throw new ConfigurationException($"Connection '{connection.Id}': invalid qqwp.gateway.");
            }
        }
    }

    private static void ValidateReconnect(ReconnectConfiguration r)
    {
        Range(r.InitialDelayMs, 100, 600000, "account.reconnect.initialDelayMs");
        Range(r.MaxDelayMs, r.InitialDelayMs, 86400000, "account.reconnect.maxDelayMs");
        if (!double.IsFinite(r.Multiplier) || r.Multiplier is < 1 or > 10) throw new ConfigurationException("account.reconnect.multiplier must be 1..10.");
        if (r.MaxAttempts is < 0 or > 1000000) throw new ConfigurationException("account.reconnect.maxAttempts must be non-negative.");
        if (!double.IsFinite(r.Jitter) || r.Jitter is < 0 or > 1) throw new ConfigurationException("account.reconnect.jitter must be 0..1.");
    }

    private static void ApplyEnvironment(HostConfiguration c)
    {
        var managementListen = Environment.GetEnvironmentVariable("QQBOT_MANAGEMENT_LISTEN");
        if (!string.IsNullOrWhiteSpace(managementListen)) c.Management.Listen = managementListen;
        var token = Environment.GetEnvironmentVariable("QQBOT_MANAGEMENT_TOKEN_FILE");
        if (!string.IsNullOrWhiteSpace(token)) c.Management.TokenFile = token;
        var maxBytes = GetInt("QQBOT_RESOURCES_MAX_BYTES");
        if (maxBytes is not null) c.Resources.MaxBytes = maxBytes.Value;
        var timeout = GetInt("QQBOT_RESOURCES_TIMEOUT_SECONDS");
        if (timeout is not null) c.Resources.TimeoutSeconds = timeout.Value;
        var logDir = Environment.GetEnvironmentVariable("QQBOT_LOGGING_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(logDir)) c.Logging.Directory = logDir;
        foreach (var account in c.Accounts)
        {
            var prefix = "QQBOT_ACCOUNT_" + Sanitize(account.Id) + "_";
            account.Enabled = GetBool(prefix + "ENABLED") ?? account.Enabled;
            account.AutoReconnect = GetBool(prefix + "AUTO_RECONNECT") ?? account.AutoReconnect;
        }
        foreach (var connection in c.Connections)
        {
            var prefix = "QQBOT_CONNECTION_" + Sanitize(connection.Id) + "_";
            connection.Enabled = GetBool(prefix + "ENABLED") ?? connection.Enabled;
            var listen = Environment.GetEnvironmentVariable(prefix + "LISTEN");
            if (!string.IsNullOrWhiteSpace(listen) && connection.OneBot is not null)
            {
                connection.OneBot.Listen = listen;
                if (connection.OneBot.Forward is not null) connection.OneBot.Forward.Listen = listen;
            }
        }
    }

    private static string Sanitize(string value) => new string(value.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
    private static int? GetInt(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) throw new ConfigurationException($"{name} must be an integer.");
        return value;
    }
    private static bool? GetBool(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!bool.TryParse(raw, out var value)) throw new ConfigurationException($"{name} must be true or false.");
        return value;
    }
    private static void RequireId(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) throw new ConfigurationException($"{field} must be non-empty and contain no control characters.");
    }
    private static void Range(int value, int min, int max, string field)
    {
        if (value < min || value > max) throw new ConfigurationException($"{field} must be {min}..{max}.");
    }
    private static void NormalizePaths(HostConfiguration c, string directory)
    {
        c.Management.TokenFile = Path.GetFullPath(c.Management.TokenFile, directory);
        c.Logging.Directory = Path.GetFullPath(c.Logging.Directory, directory);
        c.Resources.AllowedRoots = c.Resources.AllowedRoots.Select(x => Path.GetFullPath(x, directory)).ToList();
        foreach (var connection in c.Connections)
        {
            if (connection.OneBot?.Forward is not null) connection.OneBot.Forward.AccessTokenFile = Absolute(connection.OneBot.Forward.AccessTokenFile, directory);
            foreach (var reverse in connection.OneBot?.ReverseWebSockets ?? []) reverse.AccessTokenFile = Absolute(reverse.AccessTokenFile, directory);
            foreach (var post in connection.OneBot?.HttpPost ?? []) post.AccessTokenFile = Absolute(post.AccessTokenFile, directory);
            if (!string.IsNullOrWhiteSpace(connection.OneBot?.AccessTokenFile))
                connection.OneBot.AccessTokenFile = Path.GetFullPath(connection.OneBot.AccessTokenFile, directory);
        }
    }

    private static string? Absolute(string? path, string directory) => string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(path, directory);

    internal static ConnectionConfiguration ParseConnection(string json)
    {
        using var document = JsonDocument.Parse(json);
        RejectDuplicateProperties(document.RootElement);
        return JsonSerializer.Deserialize<ConnectionConfiguration>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new ConfigurationException("Connection must be a JSON object.");
    }
}

internal sealed class StrictEnumConverter : System.Text.Json.Serialization.JsonStringEnumConverter
{
    public StrictEnumConverter() : base(namingPolicy: null, allowIntegerValues: false) { }
}

internal static class ManagementEndpoint
{
    public static bool TryParse(string value, out Uri? endpoint, out string error)
    {
        endpoint = null;
        error = "";
        if (value.StartsWith("tcp:", StringComparison.Ordinal))
        {
            if (!TryParseHostPort(value[4..], out var uri)) { error = "management.listen must be tcp:loopback-host:port."; return false; }
            endpoint = uri;
            return true;
        }
        if (value.StartsWith("pipe:", StringComparison.Ordinal))
        {
            var name = value[5..];
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not '-' and not '_' and not '.'))
            { error = "management.listen pipe name contains unsupported characters."; return false; }
            endpoint = new Uri("pipe://" + name);
            return true;
        }
        if (value.StartsWith("unix:", StringComparison.Ordinal))
        {
            var name = value[5..];
            if (!Path.IsPathRooted(name) || name.Length > 100 || name.Any(char.IsControl))
            { error = "management.listen unix path must be absolute and contain no control characters."; return false; }
            endpoint = new Uri("unix://" + name);
            return true;
        }
        error = "management.listen must be pipe:<name>, unix:<absolute-path>, or tcp:127.0.0.1:<port> / tcp:[::1]:<port>.";
        return false;
    }

    public static bool TryParseHttp(string value, out Uri endpoint, out string error)
    {
        error = "";
        if (!Uri.TryCreate(value, UriKind.Absolute, out endpoint!) || (endpoint.Scheme != "http" && endpoint.Scheme != "https") ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || endpoint.AbsolutePath != "/" || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
        { error = "listener must be an absolute http(s) origin such as http://127.0.0.1:3000."; return false; }
        if (!TryParseHostPort(endpoint.Authority, out _)) { error = "listener has an invalid host or port."; return false; }
        if (endpoint.Host.Equals("0.0.0.0", StringComparison.Ordinal) || endpoint.Host.Equals("[::]", StringComparison.Ordinal) || endpoint.Host.Equals("::", StringComparison.Ordinal))
        { error = "wildcard listeners require an explicit host address and allowRemote=true."; return false; }
        return true;
    }

    public static bool TryParseHostPort(string value, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(value) || value.Contains("://", StringComparison.Ordinal) || value.IndexOfAny(['/', '?', '#', '@']) >= 0) return false;
        var candidate = value.Contains("://") ? value : "http://" + value;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri!) || uri.Host.Length == 0) return false;
        if (uri.Port is < 1 or > 65535) return false;
        return true;
    }

    public static bool IsLoopback(string host) => IPAddress.TryParse(host, out var ip)
        ? IPAddress.IsLoopback(ip)
        : host.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    public static bool TryParseLocalManagement(string value, out Uri? endpoint, out string error)
    {
        endpoint = null;
        if (!TryParse(value, out endpoint, out error)) return false;
        if (value.StartsWith("tcp:", StringComparison.Ordinal) && !IsLoopback(endpoint!.Host))
        { error = "Non-loopback management listeners are not supported."; return false; }
        return true;
    }
}
