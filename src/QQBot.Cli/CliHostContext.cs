using QQBot.Host;
using QQBot.Host.Configuration;

namespace QQBot.Cli;

/// <summary>Resolves configuration without building a Host or touching its databases.</summary>
public sealed class CliHostContext
{
    private CliHostContext(HostApplicationBuilder builder, string dataDirectory)
    {
        Builder = builder;
        Configuration = builder.Configuration;
        DataDirectory = dataDirectory;
        ConfigPath = builder.ConfigPath;
    }

    public HostApplicationBuilder Builder { get; }
    public HostConfiguration Configuration { get; }
    public string DataDirectory { get; }
    public string ConfigPath { get; }

    public static CliHostContext Load(CliInvocation invocation)
    {
        var environmentData = Environment.GetEnvironmentVariable("QQBOT_DATA_DIR");
        var dataDirectory = invocation.DataDirectory
            ?? (string.IsNullOrWhiteSpace(environmentData) ? null : environmentData);
        try
        {
            // Passing the environment value explicitly gives CLI and Host identical
            // default token/log/socket relocation semantics.
            var builder = new HostApplicationBuilder(invocation.ConfigPath, dataDirectory);
            return new CliHostContext(builder, builder.DataDirectory);
        }
        catch (ConfigurationException ex) { throw new ConfigurationCliException(ex.Message); }
        catch (System.Text.Json.JsonException ex) { throw new ConfigurationCliException($"Invalid configuration JSON: {ex.Message}"); }
        catch (IOException ex) { throw new ConfigurationCliException($"Cannot read configuration: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { throw new ConfigurationCliException($"Cannot access configuration: {ex.Message}"); }
        catch (ArgumentException ex) { throw new ConfigurationCliException($"Invalid configuration path or value: {ex.Message}"); }
        catch (NotSupportedException ex) { throw new ConfigurationCliException($"Unsupported configuration path or value: {ex.Message}"); }
    }
}
