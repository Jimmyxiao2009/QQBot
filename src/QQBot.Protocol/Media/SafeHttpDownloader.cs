using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace QQBot.Protocol.Media;

public sealed record DownloadedMedia(byte[] Bytes, string ContentType, string? ETag);

/// <summary>
/// Bounded HTTPS downloader with no cookie jar and no credential input. Redirects are rejected;
/// DNS is resolved by the policy and the socket is pinned to a validated public address.
/// </summary>
public sealed class SafeHttpDownloader : IDisposable
{
    private readonly SafeHttpUriPolicy _policy;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public SafeHttpDownloader(SafeHttpUriPolicy policy, HttpClient? http = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        if (http is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                Credentials = null,
                ConnectCallback = ConnectValidatedAsync
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            _ownsHttp = true;
        }
        else
        {
            _http = http;
        }
    }

    public async Task<DownloadedMedia> DownloadAsync(Uri uri, int maximumBytes, CancellationToken cancellationToken = default)
    {
        _policy.Validate(uri);
        if (maximumBytes is <= 0 or > 128 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException("Media redirects are not permitted.", null, response.StatusCode);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maximumBytes)
            throw new InvalidDataException("Media response exceeds the configured size limit.");

        string contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException("Media response exceeds the configured size limit.");
            output.Write(buffer, 0, read);
        }
        return new DownloadedMedia(output.ToArray(), contentType,
            response.Headers.ETag is { } etag ? etag.ToString() : null);
    }

    private async ValueTask<Stream> ConnectValidatedAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        string host = context.DnsEndPoint.Host;
        if (!_policy.IsAllowedHost(host) || (_policy.AllowHttp == false && context.DnsEndPoint.Port != 443))
            throw new HttpRequestException("Media connection host or port is not permitted.");
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        IPAddress[] publicAddresses = addresses.Where(SafeHttpUriPolicy.IsPublicAddress).ToArray();
        if (publicAddresses.Length == 0)
            throw new HttpRequestException("Media host did not resolve to a public address.");
        Exception? last = null;
        foreach (IPAddress address in publicAddresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception)
            {
                socket.Dispose();
                last = exception;
            }
        }
        throw new HttpRequestException("Unable to connect to a validated media address.", last);
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
