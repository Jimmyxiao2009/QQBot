using System.Text.Json;
using QQBot.Host.Configuration;

namespace QQBot.Host.Tests;

public sealed class ConfigurationLoaderTests
{
    [Theory]
    [InlineData("""{"version":1,"unknown":true}""")]
    [InlineData("""{"version":1,"accounts":[{"id":"account-a","unknown":true}]}""")]
    [InlineData("""{"version":1,"management":{"unknown":true}}""")]
    public void Unknown_fields_are_rejected(string json)
    {
        Assert.ThrowsAny<JsonException>(() => ConfigurationLoader.Parse(json));
    }

    [Fact]
    public void Duplicate_properties_are_rejected_case_insensitively()
    {
        const string json = """{"version":1,"Version":1}""";

        var error = Assert.Throws<ConfigurationException>(() => ConfigurationLoader.Parse(json));

        Assert.Contains("Duplicate JSON property", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tcp:127.0.0.1:0")]
    [InlineData("tcp:127.0.0.1:65536")]
    [InlineData("tcp:127.0.0.1:-1")]
    [InlineData("tcp:127.0.0.1:not-a-port")]
    [InlineData("tcp:[::1]:0")]
    public void Invalid_management_ports_are_rejected(string listen)
    {
        var json = $"{{\"version\":1,\"management\":{{\"listen\":\"{listen}\"}}}}";

        var error = Assert.Throws<ConfigurationException>(() => ConfigurationLoader.Parse(json));

        Assert.Contains("management.listen", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tcp:0.0.0.0:3100")]
    [InlineData("tcp:[::]:3100")]
    [InlineData("tcp:192.0.2.10:3100")]
    [InlineData("tcp:example.com:3100")]
    public void Non_loopback_management_listeners_are_rejected(string listen)
    {
        var json = $"{{\"version\":1,\"management\":{{\"listen\":\"{listen}\"}}}}";

        var error = Assert.Throws<ConfigurationException>(() => ConfigurationLoader.Parse(json));

        Assert.Contains("Non-loopback", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public void Http_post_retry_attempts_outside_zero_through_ten_are_rejected(int maxAttempts)
    {
        var json = ConfigurationWithPostRetry(maxAttempts);

        var error = Assert.Throws<ConfigurationException>(() => ConfigurationLoader.Parse(json));

        Assert.Contains("maxAttempts", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void Http_post_retry_attempt_boundaries_are_accepted(int maxAttempts)
    {
        var configuration = ConfigurationLoader.Parse(ConfigurationWithPostRetry(maxAttempts));

        Assert.Equal(maxAttempts, configuration.Connections.Single().OneBot!.HttpPost.Single().Retry.MaxAttempts);
    }

    [Fact]
    public void Non_loopback_cleartext_post_target_requires_an_access_token_file()
    {
        const string json = """
        {
          "version": 1,
          "management":{"listen":"tcp:127.0.0.1:6700"},
          "accounts": [{"id":"account-a"}],
          "connections": [{
            "id":"connection-a",
            "accountId":"account-a",
            "kind":"onebot",
            "oneBot": {
              "forward":{"enabled":false,"listen":"http://127.0.0.1:3000"},
              "httpPost":[{"id":"post-a","url":"http://example.com/post"}]
            }
          }]
        }
        """;

        var error = Assert.Throws<ConfigurationException>(() => ConfigurationLoader.Parse(json));

        Assert.Contains("accessTokenFile", error.Message, StringComparison.Ordinal);
    }

    private static string ConfigurationWithPostRetry(int maxAttempts) => $$"""
    {
      "version": 1,
      "management":{"listen":"tcp:127.0.0.1:6700"},
      "accounts": [{"id":"account-a"}],
      "connections": [{
        "id":"connection-a",
        "accountId":"account-a",
        "kind":"onebot",
        "oneBot": {
          "forward":{"enabled":false,"listen":"http://127.0.0.1:3000"},
          "httpPost":[{
            "id":"post-a",
            "url":"http://127.0.0.1:3001/post",
            "retry":{"initialDelayMs":100,"maxDelayMs":1000,"maxAttempts":{{maxAttempts}}}
          }]
        }
      }]
    }
    """;
}
