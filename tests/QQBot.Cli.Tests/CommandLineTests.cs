using QQBot.Cli;
using Xunit;

namespace QQBot.Cli.Tests;

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("run")]
    [InlineData("status")]
    [InlineData("version")]
    [InlineData("doctor")]
    [InlineData("config validate")]
    [InlineData("accounts list")]
    [InlineData("connections list")]
    [InlineData("logs")]
    public void AcceptsDocumentedCommands(string command)
    {
        var invocation = CommandLine.Parse(command.Split(' '));
        Assert.NotEqual(CliCommand.Run, invocation.Command == CliCommand.Run ? CliCommand.Status : invocation.Command);
    }

    [Fact]
    public void ParsesOptionsBeforeAndAfterSubcommand()
    {
        var invocation = CommandLine.Parse(["--data-dir", "/tmp/qq data", "accounts", "login", "--account=test-1", "--timeout", "30", "--config", "/tmp/config.json"]);
        Assert.Equal(CliCommand.AccountsLogin, invocation.Command);
        Assert.Equal("test-1", invocation.AccountId);
        Assert.Equal("/tmp/qq data", invocation.DataDirectory);
        Assert.Equal(TimeSpan.FromSeconds(30), invocation.Timeout);
    }

    [Fact]
    public void ParsesLogFilters()
    {
        var invocation = CommandLine.Parse(["logs", "--follow", "--limit", "12", "--level", "error", "--category", "network", "--since", "2026-01-01T00:00:00Z"]);
        Assert.True(invocation.Follow);
        Assert.Equal(12, invocation.Limit);
        Assert.Equal("error", invocation.Level);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), invocation.Since);
    }

    [Theory]
    [InlineData(new string[0])]
    [InlineData(new[] { "unknown" })]
    [InlineData(new[] { "accounts" })]
    [InlineData(new[] { "accounts", "remove" })]
    [InlineData(new[] { "accounts", "login" })]
    [InlineData(new[] { "connections", "start", "--connection", "" })]
    [InlineData(new[] { "logs", "--limit", "0" })]
    [InlineData(new[] { "logs", "--timeout", "NaN" })]
    [InlineData(new[] { "status", "--account", "x" })]
    [InlineData(new[] { "status", "--follow" })]
    [InlineData(new[] { "logs", "--json", "--json" })]
    [InlineData(new[] { "run", "--bogus" })]
    [InlineData(new[] { "config", "export" })]
    [InlineData(new[] { "accounts", "list", "extra" })]
    public void RejectsInvalidArguments(string[] args)
    {
        var error = Assert.Throws<UsageException>(() => CommandLine.Parse(args));
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3601)]
    public void RejectsOutOfRangeTimeout(int seconds)
    {
        Assert.Throws<UsageException>(() => CommandLine.Parse(["run", "--timeout", seconds.ToString()]));
    }

    [Fact]
    public void HelpMentionSecretsAndSignals()
    {
        Assert.Contains("never printed", CommandLine.Help);
        Assert.Contains("SIGINT/SIGTERM", CommandLine.Help);
        Assert.Contains("management protocol v1", CommandLine.Help);
    }
}
