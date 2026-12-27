using System.Runtime.InteropServices;
using System.Text.Json;
using QQBot.Host;
using QQBot.Host.Events;
using QQBot.Native;

namespace QQBot.Cli;

/// <summary>Composes a real Host. Missing protocol/native capabilities are reported, never emulated.</summary>
public static class HostRunner
{
    public static object ProtocolStatus => new
    {
        status = "configured",
        factory = typeof(QQBot.Protocol.QqProtocol).FullName,
        onlineVerified = false,
        message = "The real QqProtocol factory is registered. Native availability and QQ login must still be verified."
    };

    public static async Task<int> RunAsync(CliInvocation invocation, CliOutput output, CancellationToken cancellationToken)
    {
        var context = CliHostContext.Load(invocation);
        using var composition = CliComposition.Create(context.Builder);
        await using var runtime = context.Builder
            .UseNativeDiagnostics(ProbeNative)
            .Build();

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var sigterm = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stopping.Cancel();
        });
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stopping.Cancel(); };
        Console.CancelKeyPress += cancel;
        var logPump = PumpLogsAsync(runtime, output, stopping.Token);
        try
        {
            runtime.Log.Write("info", "host", "QQBot Host starting.", new Dictionary<string, string?> { ["version"] = "0.1.0-alpha.1", ["config"] = context.ConfigPath });
            await runtime.StartAsync(stopping.Token);
            runtime.Log.Write("info", "host", "QQBot Host is ready; management IPC is listening.");
            await Task.Delay(Timeout.Infinite, stopping.Token);
            return ExitCodes.Success;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return ExitCodes.Success;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("protocol", StringComparison.OrdinalIgnoreCase))
        {
            runtime.Log.Write("error", "protocol", ex.Message);
            return ExitCodes.Unavailable;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            await stopping.CancelAsync();
            try { await composition.StopAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException) { runtime.Log.Write("warn", "host", "Background queue drain timed out; cancelling remaining work."); }
            await runtime.StopAsync();
            try { await logPump; } catch (OperationCanceledException) { }
        }
    }

    private static async Task PumpLogsAsync(HostRuntime runtime, CliOutput output, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var hostEvent in runtime.Events.ReadAllAsync(cancellationToken))
                if (hostEvent is LogHostEvent entry)
                    output.Log(new HostRuntimeLog(entry.Entry.TimestampUtc, entry.Entry.Level, entry.Entry.Category, entry.Entry.Message));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private static object ProbeNative()
    {
        try
        {
            var result = NativeCryptoInterop.SelfCheck();
            return new { status = result.Succeeded ? "ok" : "failed", available = true, selfCheckPassed = result.Succeeded, coreChecks = result.CoreChecks, webP = result.WebPCheck.ToString().ToLowerInvariant(), failure = result.Failure };
        }
        catch (NativeUnavailableException ex)
        {
            return new { status = "unavailable", available = false, selfCheckPassed = (bool?)null, message = ex.Message };
        }
    }
}
