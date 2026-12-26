using System.Net;
using QQBot.Protocol.Media;

namespace QQBot.Protocol.Tests.Network;

public sealed class MediaSafetyTests
{
    [Fact]
    public void UriPolicyRejectsCredentialAndHostSmugglingPaths()
    {
        var policy = new SafeHttpUriPolicy(["qq.com"]);
        Assert.Equal("https://qpic.qq.com/a", policy.Validate(new Uri("https://qpic.qq.com/a")).ToString());
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("https://qq.com.evil.test/a")));
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("https://user:pass@qq.com/a")));
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("http://qq.com/a")));
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("https://qq.com:8443/a")));
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("https://127.0.0.1/a")));
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("https://[::1]/a")));
        var literalPolicy = new SafeHttpUriPolicy(["127.0.0.1", "fd00::1"]);
        Assert.Throws<UriFormatException>(() => literalPolicy.Validate(new Uri("https://127.0.0.1/a")));
        Assert.Throws<UriFormatException>(() => literalPolicy.Validate(new Uri("https://[fd00::1]/a")));
    }

    [Fact]
    public void UriPolicyAllowsOnlyExplicitHttpOptIn()
    {
        var policy = new SafeHttpUriPolicy(["example.test"], allowHttp: true);
        Assert.NotNull(policy.Validate(new Uri("http://example.test/a")));
        Assert.Throws<UriFormatException>(() => policy.Validate(new Uri("https://example.test:444/a")));
    }

    [Fact]
    public async Task DownloaderEnforcesBoundAndNeverAddsCookies()
    {
        var policy = new SafeHttpUriPolicy(["example.test"]);
        using var http = new HttpClient(new CapturingHandler());
        using var downloader = new SafeHttpDownloader(policy, http);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            downloader.DownloadAsync(new Uri("https://example.test/large"), maximumBytes: 16));
        Assert.Null(CapturingHandler.LastCookie);
    }

    [Fact]
    public async Task DownloaderHonorsCancellation()
    {
        var policy = new SafeHttpUriPolicy(["example.test"]);
        using var http = new HttpClient(new CapturingHandler());
        using var downloader = new SafeHttpDownloader(policy, http);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            downloader.DownloadAsync(new Uri("https://example.test/a"), 1024, cancellation.Token));
    }

    [Fact]
    public async Task DownloaderRejectsRedirectResponses()
    {
        var policy = new SafeHttpUriPolicy(["example.test"]);
        using var http = new HttpClient(new RedirectHandler());
        using var downloader = new SafeHttpDownloader(policy, http);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            downloader.DownloadAsync(new Uri("https://example.test/a"), 1024));
    }

    [Fact]
    public async Task HighwayRejectsMismatchedLengthBeforeNetwork()
    {
        using var content = new MemoryStream(new byte[] { 1 });
        var client = new HighwayClient(new TestCrypto());
        await Assert.ThrowsAsync<ArgumentException>(() => client.UploadAsync(content, 2, 1, 1, new byte[16], [],
            [new HighwayEndpoint("8.8.8.8", 80)], CancellationToken.None));
    }

    [Fact]
    public async Task HighwayPreCanceledUploadDoesNotOpenSocket()
    {
        using var content = new MemoryStream(new byte[] { 1 });
        var client = new HighwayClient(new TestCrypto());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.UploadAsync(content, 1, 1, 1,
            new byte[16], [], [new HighwayEndpoint("8.8.8.8", 80)], cancellation.Token));
    }

    [Fact]
    public void HighwayEndpointConversionPreservesBothEndianCandidates()
    {
        IReadOnlyList<HighwayEndpoint> endpoints = HighwayClient.BuildEndpoints([0x01020304u], [8080]);
        Assert.Equal(new[] { "4.3.2.1", "1.2.3.4" }, endpoints.Select(static endpoint => endpoint.Host));
        Assert.All(endpoints, static endpoint => Assert.Equal(8080, endpoint.Port));
    }

    [Fact]
    public async Task ImageLoaderReadsPngDimensionsWithinBound()
    {
        byte[] png = new byte[24];
        png[0] = 0x89;
        png[1] = (byte)'P';
        png[2] = (byte)'N';
        png[3] = (byte)'G';
        png[16] = 0x01;
        png[17] = 0x02;
        png[20] = 0x03;
        png[21] = 0x04;
        using var content = new MemoryStream(png);
        LoadedImage image = await new ImageLoader(new TestCrypto()).LoadAsync(content);
        Assert.Equal(258u, image.Width);
        Assert.Equal(772u, image.Height);
        Assert.Equal(".png", image.Extension);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public static string? LastCookie { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastCookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join(",", values) : null;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new string('x', 32))
            });
        }
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://evil.test/");
            return Task.FromResult(response);
        }
    }
}
