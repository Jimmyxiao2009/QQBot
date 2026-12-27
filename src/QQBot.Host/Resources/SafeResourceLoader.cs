using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using QQBot.Host.Configuration;

namespace QQBot.Host.Resources;

public sealed class ResourceSecurityException : Exception
{
    public ResourceSecurityException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record LoadedResource(byte[] Bytes, string ContentType, string Source);

/// <summary>Loads only explicitly allowed local files, bounded Base64, or public HTTPS resources.</summary>
public sealed class SafeResourceLoader : IAsyncDisposable
{
    private readonly ResourceConfiguration _configuration;
    private readonly HttpClient _http;

    public SafeResourceLoader(ResourceConfiguration configuration)
    {
        _configuration = configuration;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(configuration.TimeoutSeconds),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None,
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await ValidatePublicHostAsync(context.DnsEndPoint.Host, ct);
                var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(configuration.TimeoutSeconds) };
    }

    public async Task<LoadedResource> LoadAsync(string input, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new ResourceSecurityException("Resource input is empty.");
        input = input.Trim();
        if (input.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || input.StartsWith("base64://", StringComparison.OrdinalIgnoreCase) || input.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
            return await LoadBase64Async(input, cancellationToken);
        if (input.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return await LoadHttpsAsync(input, cancellationToken);
        return await LoadLocalAsync(input, cancellationToken);
    }

    private Task<LoadedResource> LoadBase64Async(string input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_configuration.AllowBase64) throw new ResourceSecurityException("Base64 resources are disabled.");
        const string prefix = "data:application/octet-stream;base64,";
        string payload;
        if (input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) payload = input[prefix.Length..];
        else if (input.StartsWith("base64://", StringComparison.OrdinalIgnoreCase)) payload = input[9..];
        else if (input.StartsWith("base64:", StringComparison.OrdinalIgnoreCase)) payload = input[7..];
        else throw new ResourceSecurityException("Only base64:// or data:application/octet-stream;base64 resources are supported.");
        var maximum = (long)Math.Ceiling(_configuration.MaxBytes / 3.0) * 4 + 4;
        if (payload.Length > maximum) throw new ResourceSecurityException("Base64 resource exceeds the configured limit.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(payload); }
        catch (FormatException ex) { throw new ResourceSecurityException("Invalid Base64 resource.", ex); }
        if (bytes.Length > _configuration.MaxBytes) throw new ResourceSecurityException("Base64 resource exceeds the configured limit.");
        return Task.FromResult(new LoadedResource(bytes, "application/octet-stream", "base64"));
    }

    private async Task<LoadedResource> LoadLocalAsync(string path, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        var resolvedPath = ResolveExistingPath(path);
        var root = _configuration.AllowedRoots.Select(Path.GetFullPath).Select(ResolveExistingPath).FirstOrDefault(root => IsWithin(root, resolvedPath));
        if (root is null) throw new ResourceSecurityException("Local path is outside resources.allowedRoots.");
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            if (info.Length > _configuration.MaxBytes) throw new ResourceSecurityException("Local file exceeds the configured limit.");
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (OperatingSystem.IsLinux())
            {
                var descriptor = stream.SafeFileHandle.DangerousGetHandle().ToInt32();
                var openedPath = File.ResolveLinkTarget($"/proc/self/fd/{descriptor}", returnFinalTarget: true)?.FullName;
                if (openedPath is null || !_configuration.AllowedRoots.Select(Path.GetFullPath).Select(ResolveExistingPath).Any(allowed => IsWithin(allowed, openedPath)))
                    throw new ResourceSecurityException("Opened file is outside resources.allowedRoots.");
            }
            var bytes = await ReadBoundedAsync(stream, ct);
            return new LoadedResource(bytes, GetContentType(path), "file");
        }
        if (Directory.Exists(path)) throw new ResourceSecurityException("A regular file is required.");
        throw new ResourceSecurityException("Local file does not exist.");
    }

    private async Task<LoadedResource> LoadHttpsAsync(string input, CancellationToken ct)
    {
        if (!_configuration.AllowHttpsUrls) throw new ResourceSecurityException("HTTPS resources are disabled.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_configuration.TimeoutSeconds));
        var timeoutToken = timeout.Token;
        var current = input;
        for (var redirect = 0; redirect <= _configuration.MaxRedirects; redirect++)
        {
            if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
                throw new ResourceSecurityException("Only default-port HTTPS resource URLs without embedded credentials are allowed.");
            await ValidatePublicHostAsync(uri.DnsSafeHost, timeoutToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            request.Headers.UserAgent.ParseAdd("QQBot-Host/0.1");
            // Deliberately no Cookie header: user-controlled URLs never receive QQ protocol cookies.
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutToken);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (redirect == _configuration.MaxRedirects) throw new ResourceSecurityException("Too many resource redirects.");
                if (location is null) throw new ResourceSecurityException("Redirect response has no Location header.");
                current = new Uri(uri, location).AbsoluteUri;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > _configuration.MaxBytes)
                throw new ResourceSecurityException("Remote resource exceeds the configured limit.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeoutToken);
            var bytes = await ReadBoundedAsync(stream, timeoutToken);
            return new LoadedResource(bytes, response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream", "https");
        }
        throw new ResourceSecurityException("Too many resource redirects.");
    }

    private async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(chunk, ct);
            if (count == 0) break;
            if (buffer.Length + count > _configuration.MaxBytes) throw new ResourceSecurityException("Resource exceeds the configured limit.");
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }

    private static async Task<IPAddress[]> ValidatePublicHostAsync(string host, CancellationToken ct)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            throw new ResourceSecurityException("Loopback resource hosts are prohibited.");
        IPAddress[] addresses;
        try { addresses = await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException ex) { throw new ResourceSecurityException("Resource host DNS lookup failed.", ex); }
        if (addresses.Length == 0) throw new ResourceSecurityException("Resource host has no addresses.");
        foreach (var address in addresses)
        {
            var candidate = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
            if (IPAddress.IsLoopback(candidate) || candidate.IsIPv6LinkLocal || candidate.IsIPv6SiteLocal ||
                candidate.Equals(IPAddress.Any) || candidate.Equals(IPAddress.IPv6Any) || candidate.Equals(IPAddress.Broadcast))
                throw new ResourceSecurityException("Non-public resource addresses are prohibited.");
            if (candidate.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = candidate.GetAddressBytes();
                if (bytes[0] == 0 || bytes[0] == 10 || bytes[0] == 127 ||
                    (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) ||
                    (bytes[0] == 169 && bytes[1] == 254) ||
                    (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                    (bytes[0] == 192 && (bytes[1] == 168 || bytes[1] == 0 || (bytes[1] == 88 && bytes[2] == 99))) ||
                    (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)) ||
                    (bytes[0] >= 224))
                    throw new ResourceSecurityException("Private, link-local, or metadata address ranges are prohibited.");
            }
            else if (candidate.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (candidate.IsIPv6UniqueLocal || (candidate.GetAddressBytes()[0] & 0xE0) != 0x20 ||
                    candidate.GetAddressBytes().AsSpan(0, 12).SequenceEqual(new byte[12]) ||
                    candidate.ToString().StartsWith("64:ff9b::", StringComparison.OrdinalIgnoreCase) ||
                    candidate.ToString().StartsWith("2002::", StringComparison.OrdinalIgnoreCase))
                    throw new ResourceSecurityException("Non-public IPv6 resource addresses are prohibited.");
            }
        }
        return addresses;
    }

    private static bool IsWithin(string root, string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return path.Equals(fullRoot, StringComparison.Ordinal) || path.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string ResolveExistingPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0) continue;
            current = Path.Combine(current, segment);
            if (File.Exists(current) || Directory.Exists(current))
                current = File.ResolveLinkTarget(current, returnFinalTarget: true)?.FullName ?? current;
        }
        return Path.GetFullPath(current);
    }

    private static string GetContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".wav" => "audio/wav",
        ".mp3" => "audio/mpeg",
        ".ogg" => "audio/ogg",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream"
    };

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
