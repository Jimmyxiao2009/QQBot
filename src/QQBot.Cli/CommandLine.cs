namespace QQBot.Cli;

public enum CliCommand
{
    Run, Status, Version, Doctor, ConfigValidate,
    AccountsList, AccountsLogin, AccountsLogout,
    ConnectionsList, ConnectionsStart, ConnectionsStop, Logs
}

public sealed record CliInvocation(
    CliCommand Command,
    string? ConfigPath,
    string? DataDirectory,
    bool Json,
    TimeSpan Timeout,
    string? AccountId = null,
    string? ConnectionId = null,
    bool Follow = false,
    int Limit = 200,
    string? Category = null,
    string? Level = null,
    DateTimeOffset? Since = null,
    bool WaitForLogin = true);

/// <summary>Strict parser: no silent unknown options, duplicate scalar options, or positional leakage.</summary>
public static class CommandLine
{
    public static CliInvocation Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0) throw new UsageException("A command is required. Use --help for usage.");

        string? config = null, dataDir = null, account = null, connection = null;
        string? category = null, level = null, since = null;
        bool json = false, follow = false, wait = true, help = false, version = false;
        int limit = 200;
        var timeout = TimeSpan.FromSeconds(15);
        var command = CliCommand.Run;
        var recognized = false;
        var options = new HashSet<string>(StringComparer.Ordinal);
        var positional = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (token is "--help" or "-h") { help = true; continue; }
            if (token is "--version" or "-V") { version = true; continue; }
            if (!token.StartsWith('-'))
            {
                if (recognized)
                {
                    if (positional.Count == 1 && command is CliCommand.ConfigValidate or CliCommand.AccountsList or CliCommand.ConnectionsList)
                    {
                        positional.Add(token);
                        continue;
                    }
                    throw new UsageException($"Unexpected argument '{token}'.");
                }
                command = token switch
                {
                    "run" => CliCommand.Run,
                    "status" => CliCommand.Status,
                    "version" => CliCommand.Version,
                    "doctor" => CliCommand.Doctor,
                    "config" => CliCommand.ConfigValidate,
                    "accounts" => CliCommand.AccountsList,
                    "connections" => CliCommand.ConnectionsList,
                    "logs" => CliCommand.Logs,
                    _ => throw new UsageException($"Unknown command '{token}'. Use --help for usage.")
                };
                recognized = true;
                positional.Add(token);
                continue;
            }

            if (token == "--json") { SetOnce(options, token); json = true; continue; }
            if (token == "--follow") { SetOnce(options, token); follow = true; continue; }
            if (token == "--no-wait") { SetOnce(options, token); wait = false; continue; }

            var separator = token.IndexOf('=');
            var name = separator >= 0 ? token[..separator] : token;
            string Value()
            {
                SetOnce(options, name);
                if (separator >= 0) return token[(separator + 1)..];
                if (++i >= args.Count || args[i].StartsWith('-')) throw new UsageException($"Option '{name}' requires a value.");
                return args[i];
            }

            switch (name)
            {
                case "--config": config = Required(Value(), name); break;
                case "--data-dir": dataDir = Required(Value(), name); break;
                case "--timeout":
                    if (!int.TryParse(Value(), out var seconds) || seconds is < 1 or > 3600)
                        throw new UsageException("--timeout must be an integer from 1 to 3600 seconds.");
                    timeout = TimeSpan.FromSeconds(seconds);
                    break;
                case "--account": account = Required(Value(), name); break;
                case "--connection": connection = Required(Value(), name); break;
                case "--limit":
                    if (!int.TryParse(Value(), out limit) || limit is < 1 or > 1000)
                        throw new UsageException("--limit must be an integer from 1 to 1000.");
                    break;
                case "--category": category = Required(Value(), name); break;
                case "--level": level = Required(Value(), name); break;
                case "--since":
                    since = Value();
                    if (!DateTimeOffset.TryParse(since, out _)) throw new UsageException("--since must be an ISO 8601 date/time.");
                    break;
                default: throw new UsageException($"Unknown option '{name}'.");
            }
        }

        if (help || version) return new CliInvocation(CliCommand.Version, config, dataDir, json, timeout);
        if (!recognized) throw new UsageException("A command is required.");

        command = ResolveCompound(command, positional);
        ValidateCommandOptions(command, options);
        if (account is not null && command is not (CliCommand.AccountsLogin or CliCommand.AccountsLogout))
            throw new UsageException("--account is only valid for 'accounts login' and 'accounts logout'.");
        if (connection is not null && command is not (CliCommand.ConnectionsStart or CliCommand.ConnectionsStop))
            throw new UsageException("--connection is only valid for 'connections start' and 'connections stop'.");
        if (command is CliCommand.AccountsLogin or CliCommand.AccountsLogout)
            account = RequiredOption(account, "--account");
        if (command is CliCommand.ConnectionsStart or CliCommand.ConnectionsStop)
            connection = RequiredOption(connection, "--connection");
        if (command != CliCommand.Logs && options.Overlaps(["--follow", "--limit", "--category", "--level", "--since"]))
            throw new UsageException("Log options are only valid for 'logs'.");
        if (command != CliCommand.AccountsLogin && options.Contains("--no-wait"))
            throw new UsageException("--no-wait is only valid for 'accounts login'.");
        if ((command is CliCommand.AccountsLogin or CliCommand.AccountsLogout) && connection is not null)
            throw new UsageException("--connection is not valid for account commands.");
        if ((command is CliCommand.ConnectionsStart or CliCommand.ConnectionsStop) && account is not null)
            throw new UsageException("--account is not valid for connection commands.");

        return new CliInvocation(command, config, dataDir, json, timeout, account, connection, follow, limit,
            category, level, since is null ? null : DateTimeOffset.Parse(since), wait);
    }

    private static CliCommand ResolveCompound(CliCommand command, IReadOnlyList<string> args)
    {
        if (command is not (CliCommand.ConfigValidate or CliCommand.AccountsList or CliCommand.ConnectionsList)) return command;
        if (command == CliCommand.ConfigValidate)
        {
            if (args.Count == 2 && args[1] == "validate") return CliCommand.ConfigValidate;
            throw new UsageException("Usage: qqbot config validate [--config PATH].");
        }
        if (args.Count != 2) throw new UsageException($"Usage: qqbot {args[0]} <list|login|logout|start|stop>.");
        return (command, args[1]) switch
        {
            (CliCommand.AccountsList, "list") => CliCommand.AccountsList,
            (CliCommand.AccountsList, "login") => CliCommand.AccountsLogin,
            (CliCommand.AccountsList, "logout") => CliCommand.AccountsLogout,
            (CliCommand.ConnectionsList, "list") => CliCommand.ConnectionsList,
            (CliCommand.ConnectionsList, "start") => CliCommand.ConnectionsStart,
            (CliCommand.ConnectionsList, "stop") => CliCommand.ConnectionsStop,
            _ => throw new UsageException($"Unknown {args[0]} subcommand '{args[1]}'.")
        };
    }

    private static void ValidateCommandOptions(CliCommand command, HashSet<string> options)
    {
        if (command is CliCommand.AccountsList or CliCommand.ConnectionsList && options.Contains("--account"))
            throw new UsageException("--account is not valid for list commands.");
        if (command is CliCommand.AccountsLogin or CliCommand.AccountsLogout or CliCommand.ConnectionsStart or CliCommand.ConnectionsStop)
        {
            if (command is CliCommand.AccountsLogin && options.Contains("--connection")) throw new UsageException("Use --account for accounts login.");
            if (command is CliCommand.ConnectionsStart or CliCommand.ConnectionsStop && options.Contains("--account")) throw new UsageException("Use --connection for connection commands.");
        }
    }

    private static void SetOnce(HashSet<string> options, string name)
    {
        if (!options.Add(name)) throw new UsageException($"Option '{name}' was specified more than once.");
    }

    private static string Required(string value, string option) => string.IsNullOrWhiteSpace(value)
        ? throw new UsageException($"Option '{option}' requires a non-empty value.") : value;

    private static string RequiredOption(string? value, string option) => string.IsNullOrWhiteSpace(value)
        ? throw new UsageException($"Missing required option '{option}'.") : value;

    public const string Help = """
        QQBot headless CLI (management protocol v1)

        Usage:
          qqbot run [--config PATH] [--data-dir PATH]
          qqbot status [--json]
          qqbot version [--json]
          qqbot doctor [--json]
          qqbot config validate [--config PATH]
          qqbot accounts list [--json]
          qqbot accounts login --account ID [--timeout SECONDS] [--no-wait]
          qqbot accounts logout --account ID
          qqbot connections list [--json]
          qqbot connections start|stop --connection ID
          qqbot logs [--follow] [--limit 1..1000] [--category NAME] [--level LEVEL] [--since ISO8601]

        Global options:
          --config PATH       Host JSON configuration (env: QQBOT_CONFIG)
          --data-dir PATH     Private data directory (env: QQBOT_DATA_DIR)
          --timeout SECONDS   IPC/login timeout, 1..3600 (default: 15)
          --json              Emit structured JSON records for command output
          -h, --help          Show this help
          -V, --version       Show version

        Non-run commands connect to an existing local Host. Only 'accounts login' may
        start a Host when none is listening; it never starts a second Host.
        Login writes the QR PNG to an owner-only file and prints its path. Tickets
        and management tokens are never printed. SIGINT/SIGTERM gracefully stop 'run'.
        """;
}
