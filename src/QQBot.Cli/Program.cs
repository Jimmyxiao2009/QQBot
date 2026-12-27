using System.Runtime.InteropServices;
using System.Net.Sockets;
using System.Text.Json;
using QQBot.Cli;

namespace QQBot.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        CliInvocation invocation;
        try { invocation = CommandLine.Parse(args); }
        catch (CliException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            Console.Error.WriteLine("Use 'qqbot --help' for usage.");
            return ex.ExitCode;
        }

        if (args.Any(x => x is "--help" or "-h"))
        {
            Console.WriteLine(CommandLine.Help);
            return ExitCodes.Success;
        }
        if (invocation.Command == CliCommand.Version || args.Any(x => x is "--version" or "-V"))
        {
            var version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.1.0-alpha.1";
            var versionOutput = new CliOutput(Console.Out, invocation.Json);
            versionOutput.Result(new { name = "QQBot", version, protocol = "OneBot 11", managementProtocolVersion = 1 });
            return ExitCodes.Success;
        }

        var json = invocation.Json || invocation.Command == CliCommand.Run;
        var output = new CliOutput(Console.Out, json);
        using var stopping = new CancellationTokenSource();
        using var sigterm = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stopping.Cancel();
        });
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stopping.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            return invocation.Command switch
            {
                CliCommand.Run => await HostRunner.RunAsync(invocation, output, stopping.Token),
                CliCommand.Doctor => Doctor(invocation, output),
                CliCommand.ConfigValidate => ConfigValidate(invocation, output),
                _ => await ManagementCommands.ExecuteAsync(invocation, output, stopping.Token)
            };
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return ExitCodes.Cancelled;
        }
        catch (ManagementException ex)
        {
            output.Error(ex.Code ?? "management_error", ex.Message);
            return ex.ExitCode;
        }
        catch (CliException ex)
        {
            output.Error("cli_error", ex.Message);
            return ex.ExitCode;
        }
        catch (AggregateException ex)
        {
            output.Error("startup_failed", string.Join("; ", ex.Flatten().InnerExceptions.Select(error => error.Message)));
            return ExitCodes.Failure;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or SocketException)
        {
            output.Error("runtime_error", ex.Message);
            return ExitCodes.Failure;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static int Doctor(CliInvocation invocation, CliOutput output)
    {
        var context = CliHostContext.Load(invocation);
        output.Result(NativeDoctor.Inspect(context, () => HostRunner.ProtocolStatus));
        return ExitCodes.Success;
    }

    private static int ConfigValidate(CliInvocation invocation, CliOutput output)
    {
        var context = CliHostContext.Load(invocation);
        output.Result(new { valid = true, version = context.Configuration.Version, configPath = context.ConfigPath, dataDirectory = context.DataDirectory });
        return ExitCodes.Success;
    }
}
