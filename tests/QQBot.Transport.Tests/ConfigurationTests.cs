using QQBot.Transport;
using Xunit;

namespace QQBot.Transport.Tests;

public sealed class ConfigurationTests
{
    [Theory]
    [InlineData("http://0.0.0.0:5700")]
    [InlineData("http://[::]:6700")]
    [InlineData("http://192.0.2.10:5700")]
    public void NonLoopbackListenersRequireAccessToken(string listen)
    {
        Assert.Throws<InvalidOperationException>(() => new HttpListenerConfiguration { Listen = listen }.Validate());
        Assert.Throws<InvalidOperationException>(() => new WebSocketListenerConfiguration { Listen = listen }.Validate());
        new HttpListenerConfiguration { Listen = listen, AccessToken = "test-only" }.Validate();
        new WebSocketListenerConfiguration { Listen = listen, AccessToken = "test-only" }.Validate();
    }

    [Theory]
    [InlineData("http://127.0.0.1:5700")]
    [InlineData("http://[::1]:5700")]
    [InlineData("http://localhost:5700")]
    public void LoopbackListenersMayOmitAccessToken(string listen) =>
        new HttpListenerConfiguration { Listen = listen }.Validate();

    [Theory]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("http://127.0.0.1/path")]
    [InlineData("http://user:password@127.0.0.1/")]
    public void InvalidListenerUrisAreRejected(string listen) =>
        Assert.Throws<InvalidOperationException>(() => new HttpListenerConfiguration { Listen = listen }.Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(1023)]
    [InlineData(16 * 1024 * 1024 + 1)]
    public void InvalidBodyLimitsAreRejected(int maximum) =>
        Assert.Throws<InvalidOperationException>(() => new HttpListenerConfiguration { MaxRequestBytes = maximum }.Validate());

    [Fact]
    public void InvalidWebSocketLimitsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => new WebSocketListenerConfiguration { MaxClients = 0 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new WebSocketListenerConfiguration { IdleTimeout = TimeSpan.Zero }.Validate());
        Assert.Throws<InvalidOperationException>(() => new WebSocketListenerConfiguration { MaxEventQueueBytes = 1 }.Validate());
    }

    [Fact]
    public void ReverseConfigurationRejectsRemoteWithoutTokenAndInvalidReconnectPolicy()
    {
        var config = new ReverseWebSocketConfiguration { Url = "wss://example.invalid/onebot" };
        Assert.Throws<InvalidOperationException>(config.Validate);
        config = config with { AccessToken = "test-only", InitialDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromSeconds(1) };
        Assert.Throws<InvalidOperationException>(config.Validate);
        Assert.Throws<InvalidOperationException>(() => new ReverseWebSocketConfiguration { Jitter = 2 }.Validate());
    }

    [Fact]
    public void CustomHeadersCannotOverrideManagedOrContainControlCharacters()
    {
        foreach (var name in new[] { "Host", "Authorization", "Connection", "Upgrade", "Content-Length", "Transfer-Encoding" })
            Assert.Throws<InvalidOperationException>(() => new ReverseWebSocketConfiguration
            {
                Headers = new Dictionary<string, string> { [name] = "value" }
            }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ReverseWebSocketConfiguration
        {
            Headers = new Dictionary<string, string> { ["X-Test"] = "bad\r\nvalue" }
        }.Validate());
    }

    [Fact]
    public void PostConfigurationValidatesUrlsTimeoutAndRetryBounds()
    {
        Assert.Throws<InvalidOperationException>(() => new HttpPostConfiguration { Url = "file:///tmp/events" }.Validate());
        Assert.Throws<InvalidOperationException>(() => new HttpPostConfiguration { Url = "http://user:password@127.0.0.1/" }.Validate());
        Assert.Throws<InvalidOperationException>(() => new HttpPostConfiguration { Timeout = TimeSpan.Zero }.Validate());
        Assert.Throws<InvalidOperationException>(() => new HttpPostConfiguration { MaxRetries = -1 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new HttpPostConfiguration { MaxRetries = 11 }.Validate());
        // Validation only: no HTTPS request is made by this test.
        new HttpPostConfiguration { Url = "https://127.0.0.1/events" }.Validate();
    }
}
