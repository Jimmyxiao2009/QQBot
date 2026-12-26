namespace QQBot.Cli;

/// <summary>Stable process contract. Usage errors never masquerade as Host failures.</summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int Configuration = 3;
    public const int Unavailable = 4;
    public const int Management = 5;
    public const int Authentication = 6;
    public const int Cancelled = 7;
}

public sealed class CliException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

public sealed class UsageException(string message) : CliException(ExitCodes.Usage, message);
public sealed class ConfigurationCliException(string message) : CliException(ExitCodes.Configuration, message);
public sealed class UnavailableException(string message) : CliException(ExitCodes.Unavailable, message);
public sealed class ManagementException(string message, string? code = null) : CliException(ExitCodes.Management, message)
{
    public string? Code { get; } = code;
}
public sealed class AuthenticationException(string message) : CliException(ExitCodes.Authentication, message);
