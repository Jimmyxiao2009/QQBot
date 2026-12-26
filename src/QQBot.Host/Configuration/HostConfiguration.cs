namespace QQBot.Host.Configuration;

/// <summary>Credential-free, strictly validated host configuration.</summary>
public sealed class HostConfiguration
{
    public int Version { get; set; } = 1;
    public List<AccountConfiguration> Accounts { get; set; } = [];
    public List<ConnectionConfiguration> Connections { get; set; } = [];
    public ManagementConfiguration Management { get; set; } = new();
    public SecurityConfiguration Security { get; set; } = new();
    public ResourceConfiguration Resources { get; set; } = new();
    public LoggingConfiguration Logging { get; set; } = new();
}

public sealed class AccountConfiguration
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public ReconnectConfiguration Reconnect { get; set; } = new();
}

public sealed class ReconnectConfiguration
{
    public int InitialDelayMs { get; set; } = 1000;
    public int MaxDelayMs { get; set; } = 60000;
    public double Multiplier { get; set; } = 2;
    public int MaxAttempts { get; set; }
    public double Jitter { get; set; } = 0.2;
}

public sealed class ConnectionConfiguration
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string Kind { get; set; } = "onebot";
    public bool Enabled { get; set; } = true;
    public OneBotTransportConfiguration? OneBot { get; set; } = new();
    public QqwpTransportConfiguration? Qqwp { get; set; }
}

public sealed class OneBotTransportConfiguration
{
    /// <summary>HTTP API and forward WebSocket share this listener.</summary>
    public ForwardTransportConfiguration? Forward { get; set; }
    public List<ReverseWebSocketConfiguration> ReverseWebSockets { get; set; } = [];
    public List<HttpPostConfiguration> HttpPost { get; set; } = [];
    /// <summary>Legacy shorthand; normalized into Forward when Forward is omitted.</summary>
    public string Listen { get; set; } = "http://127.0.0.1:3000";
    public string? AccessTokenFile { get; set; }
    public bool AllowRemote { get; set; }
    public int MaxMessageBytes { get; set; } = 1024 * 1024;
}

public sealed class ForwardTransportConfiguration
{
    public bool Enabled { get; set; } = true;
    public string Listen { get; set; } = "http://127.0.0.1:3000";
    public string? AccessTokenFile { get; set; }
    public bool AllowRemote { get; set; }
    public int MaxMessageBytes { get; set; } = 1024 * 1024;
}

public sealed class ReverseWebSocketConfiguration
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Mode { get; set; } = "Universal";
    public string? AccessTokenFile { get; set; }
    public ReconnectConfiguration Retry { get; set; } = new();
}

public sealed class HttpPostConfiguration
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string? AccessTokenFile { get; set; }
    public ReconnectConfiguration Retry { get; set; } = new();
}

public sealed class QqwpTransportConfiguration
{
    public string Gateway { get; set; } = "msfwifi.3g.qq.com:8080";
    public bool EnableMediaHighway { get; set; } = true;
}

public sealed class ManagementConfiguration
{
    public string Listen { get; set; } = "pipe:qqbot";
    public string TokenFile { get; set; } = "./management.token";
    public int MaxFrameBytes { get; set; } = 1024 * 1024;
    public int IdleTimeoutSeconds { get; set; } = 300;
    public int MaxClients { get; set; } = 32;
}

public sealed class SecurityConfiguration
{
    public string CredentialStore { get; set; } = "platform";
    public bool AllowHeadlessKeyFile { get; set; }
}

public sealed class ResourceConfiguration
{
    public List<string> AllowedRoots { get; set; } = [];
    public bool AllowBase64 { get; set; } = true;
    public bool AllowHttpsUrls { get; set; } = true;
    public int MaxBytes { get; set; } = 10 * 1024 * 1024;
    public int TimeoutSeconds { get; set; } = 15;
    public int MaxRedirects { get; set; } = 3;
}

public sealed class LoggingConfiguration
{
    public string Directory { get; set; } = "./logs";
    public int MaxFileBytes { get; set; } = 1024 * 1024;
    public int RetainedFiles { get; set; } = 5;
    public bool IncludeMessageBodies { get; set; }
}
