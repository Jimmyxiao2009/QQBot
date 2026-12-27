using System.Net;
using System.Text.Json.Serialization;

namespace QQBot.Transport;

public record HttpListenerConfiguration
{
    public string Listen { get; init; } = "http://127.0.0.1:5700";
    public string? AccessToken { get; init; }
    public int MaxRequestBytes { get; init; } = 1024 * 1024;
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public bool Enabled { get; init; } = true;

    [JsonIgnore]
    public Uri Endpoint => new(Uri.TryCreate(Listen, UriKind.Absolute, out var uri)
        ? uri.ToString()
        : throw new InvalidOperationException("OneBot listen must be an absolute HTTP URI."), UriKind.Absolute);

    public void Validate()
    {
        if (!Uri.TryCreate(Listen, UriKind.Absolute, out var uri) || uri.Scheme != "http")
            throw new InvalidOperationException("OneBot listen must be an absolute http URI (TLS should be terminated by a trusted reverse proxy).");
        if (uri.AbsolutePath != "/")
            throw new InvalidOperationException("OneBot listen URI must not contain a path.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("OneBot listen URI must not contain user information.");
        if (MaxRequestBytes is < 1024 or > 16 * 1024 * 1024)
            throw new InvalidOperationException("MaxRequestBytes must be between 1 KiB and 16 MiB.");
        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(10))
            throw new InvalidOperationException("RequestTimeout is outside the supported range.");
        var host = uri.Host;
        if (!IPAddress.TryParse(host, out _) && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("OneBot listen host must be an IP address or localhost.");
        var loopback = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
        if (!loopback && string.IsNullOrWhiteSpace(AccessToken))
            throw new InvalidOperationException("A non-loopback OneBot listener requires an Access Token.");
    }
}

public sealed record WebSocketListenerConfiguration : HttpListenerConfiguration
{
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public int MaxClients { get; init; } = 128;
    public int MaxEventQueueBytes { get; init; } = 4 * 1024 * 1024;

    public new void Validate()
    {
        base.Validate();
        if (IdleTimeout < TimeSpan.FromSeconds(10) || MaxClients is < 1 or > 4096 || MaxEventQueueBytes is < 4096 or > 64 * 1024 * 1024)
            throw new InvalidOperationException("Invalid WebSocket limits.");
    }
}

public sealed record ReverseWebSocketConfiguration
{
    public string Id { get; init; } = "reverse";
    public string Url { get; init; } = "ws://127.0.0.1:8080/onebot/v11/ws/";
    public ReverseConnectionMode Mode { get; init; } = ReverseConnectionMode.Universal;
    public string? AccessToken { get; init; }
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; init; } = true;
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMinutes(1);
    public double Jitter { get; init; } = 0.2;
    public int MaxMessageBytes { get; init; } = 1024 * 1024;
    public int MaxAttempts { get; init; }
    public double Multiplier { get; init; } = 2;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new InvalidOperationException("Reverse WebSocket id is required.");
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("ws" or "wss"))
            throw new InvalidOperationException("Reverse WebSocket URL must use ws or wss.");
        var local = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip);
        if (!local && string.IsNullOrWhiteSpace(AccessToken))
            throw new InvalidOperationException("A non-loopback reverse WebSocket target requires an Access Token.");
        if (InitialDelay < TimeSpan.FromMilliseconds(100) || MaxDelay < InitialDelay || Jitter is < 0 or > 1 || MaxMessageBytes is < 1024 or > 16 * 1024 * 1024 ||
            MaxAttempts < 0 || !double.IsFinite(Multiplier) || Multiplier is < 1 or > 10)
            throw new InvalidOperationException("Invalid reconnect policy.");
        if (Headers.Keys.Any(k => k.Equals("Host", StringComparison.OrdinalIgnoreCase) || k.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("Connection", StringComparison.OrdinalIgnoreCase) || k.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) || k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || k.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Host and Authorization headers are managed by the transport.");
        if (Headers.Any(h => h.Key.Any(char.IsControl) || h.Value.Any(char.IsControl)))
            throw new InvalidOperationException("Headers cannot contain control characters.");
    }
}

public enum ReverseConnectionMode { Universal, Api, Events }

public sealed record HttpPostConfiguration
{
    public string Id { get; init; } = "post";
    public string Url { get; init; } = "http://127.0.0.1:8080/onebot/v11/http/";
    public string? Secret { get; init; }
    public bool Enabled { get; init; } = true;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    public int MaxRetries { get; init; } = 3;
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMilliseconds(200);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);
    public double Multiplier { get; init; } = 2;
    public double Jitter { get; init; } = 0.1;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new InvalidOperationException("HTTP POST id is required.");
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("HTTP POST URL must be an absolute http URI.");
        if (Timeout <= TimeSpan.Zero || MaxRetries is < 0 or > 10 || InitialDelay < TimeSpan.Zero || MaxDelay < InitialDelay ||
            !double.IsFinite(Multiplier) || Multiplier is < 1 or > 10 || !double.IsFinite(Jitter) || Jitter is < 0 or > 1)
            throw new InvalidOperationException("Invalid HTTP POST retry/timeout policy.");
    }
}
