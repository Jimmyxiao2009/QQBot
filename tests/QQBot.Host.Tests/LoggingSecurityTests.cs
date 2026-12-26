using QQBot.Host.Configuration;
using QQBot.Host.Logging;

namespace QQBot.Host.Tests;

public sealed class LoggingSecurityTests
{
    [Theory]
    [InlineData("token=top-secret", "top-secret")]
    [InlineData("access_token: another-secret", "another-secret")]
    [InlineData("Authorization=Bearer abc.def", "abc.def")]
    [InlineData("password= hunter2", "hunter2")]
    [InlineData("cookie=session=very-secret", "very-secret")]
    public void Sensitive_pairs_and_bearer_values_are_redacted(string message, string secret)
    {
        var redacted = new LogRedactor().Redact(message);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
        Assert.Contains("[redacted]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Url_userinfo_fragment_and_sensitive_query_values_are_redacted()
    {
        var redacted = new LogRedactor().Redact(
            "https://user:password@example.com/callback?access_token=abc&qq=12345&safe=ok#fragment");

        Assert.DoesNotContain("user", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("password", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("12345", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("fragment", redacted, StringComparison.Ordinal);
        Assert.Contains("safe=ok", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Extremely_long_log_messages_are_truncated()
    {
        var redacted = new LogRedactor().Redact(new string('x', 40000));

        Assert.EndsWith("[truncated]", redacted, StringComparison.Ordinal);
        Assert.True(redacted.Length < 40000);
    }

    [Fact]
    public async Task Structured_log_redacts_memory_and_disk_entries()
    {
        using var temporary = new TestTemporaryDirectory();
        var log = new BoundedStructuredLog(new LoggingConfiguration { Directory = temporary.Path });
        try
        {
            log.Write("info", "security", "token=memory-secret", new Dictionary<string, string?>
            {
                ["authorization"] = "Bearer disk-secret",
                ["safe"] = "visible"
            });
            await WaitForDiskEntryCountAsync(temporary.Path, 1);

            var entry = Assert.Single(log.Query(category: "security"));
            Assert.DoesNotContain("memory-secret", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("disk-secret", entry.Properties!["authorization"]!, StringComparison.Ordinal);
            Assert.Equal("visible", entry.Properties["safe"]);
            var disk = await File.ReadAllTextAsync(System.IO.Path.Combine(temporary.Path, "host.log"));
            Assert.DoesNotContain("memory-secret", disk, StringComparison.Ordinal);
            Assert.DoesNotContain("disk-secret", disk, StringComparison.Ordinal);
        }
        finally
        {
            log.Dispose();
        }
    }

    [Fact]
    public async Task Structured_log_honors_the_configured_recent_capacity()
    {
        using var temporary = new TestTemporaryDirectory();
        var log = new BoundedStructuredLog(
            new LoggingConfiguration { Directory = temporary.Path },
            capacity: 2);
        try
        {
            log.Write("info", "test", "first");
            log.Write("info", "test", "second");
            log.Write("info", "test", "third");
            await WaitForDiskEntryCountAsync(temporary.Path, 3);

            Assert.Equal(new[] { "second", "third" }, log.Query(category: "test").Select(x => x.Message));
        }
        finally
        {
            log.Dispose();
        }
    }

    private static async Task WaitForDiskEntryCountAsync(string directory, int expected)
    {
        var path = System.IO.Path.Combine(directory, "host.log");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(path) || (await File.ReadAllLinesAsync(path, timeout.Token)).Length < expected)
            await Task.Delay(10, timeout.Token);
    }
}
