using QQBot.Cli;
using Xunit;

namespace QQBot.Cli.Tests;

public sealed class ExitCodeTests
{
    [Theory]
    [InlineData(ExitCodes.Success, 0)]
    [InlineData(ExitCodes.Failure, 1)]
    [InlineData(ExitCodes.Usage, 2)]
    [InlineData(ExitCodes.Configuration, 3)]
    [InlineData(ExitCodes.Unavailable, 4)]
    [InlineData(ExitCodes.Management, 5)]
    [InlineData(ExitCodes.Authentication, 6)]
    [InlineData(ExitCodes.Cancelled, 7)]
    public void ProcessContractIsStable(int actual, int expected) => Assert.Equal(expected, actual);

    [Fact]
    public void TypedFailuresPreserveTheirExitCode()
    {
        Assert.Equal(2, new UsageException("bad arguments").ExitCode);
        Assert.Equal(3, new ConfigurationCliException("bad config").ExitCode);
        Assert.Equal(4, new UnavailableException("missing Host").ExitCode);
        Assert.Equal(5, new ManagementException("failed", "command_failed").ExitCode);
        Assert.Equal(6, new AuthenticationException("bad token").ExitCode);
    }
}
