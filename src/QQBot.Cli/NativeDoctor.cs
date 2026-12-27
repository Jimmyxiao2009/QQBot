using QQBot.Native;

namespace QQBot.Cli;

public sealed record DoctorReport(
    string Status,
    string ConfigPath,
    string DataDirectory,
    bool ConfigValid,
    bool StorageWritable,
    string? StorageError,
    object Native,
    object Protocol,
    IReadOnlyList<string> Limitations);

/// <summary>Local diagnostics only. It never logs in, opens an account DB, or claims a native pass when unavailable.</summary>
public static class NativeDoctor
{
    public static DoctorReport Inspect(CliHostContext context, Func<object?>? protocolStatus = null)
    {
        var configValid = true;
        string? storageError = null;
        var storageWritable = CheckStorage(context.DataDirectory, out storageError);
        object native;
        var nativeOk = false;
        try
        {
            var result = NativeCryptoInterop.SelfCheck();
            nativeOk = result.Succeeded;
            native = new
            {
                status = result.Succeeded ? "ok" : "failed",
                available = true,
                selfCheckPassed = result.Succeeded,
                coreChecks = result.CoreChecks,
                webP = result.WebPCheck.ToString().ToLowerInvariant(),
                failure = result.Failure
            };
        }
        catch (NativeUnavailableException ex)
        {
            native = new { status = "unavailable", available = false, selfCheckPassed = (bool?)null, message = ex.Message };
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            native = new { status = "failed", available = false, selfCheckPassed = false, message = ex.Message };
        }
        var protocol = protocolStatus?.Invoke() ?? new { status = "not_configured", message = "No complete IQQProtocol factory is registered in this build." };
        var status = nativeOk && storageWritable ? "ok" : "degraded";
        return new DoctorReport(status, context.ConfigPath, context.DataDirectory, configValid, storageWritable, storageError,
            native, protocol, ["Native QQ authentication and a real account login have not been verified by doctor."]);
    }

    private static bool CheckStorage(string dataDirectory, out string? error)
    {
        error = null;
        string? probe = null;
        try
        {
            Directory.CreateDirectory(dataDirectory);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            probe = Path.Combine(dataDirectory, ".storage-probe-" + Guid.NewGuid().ToString("N"));
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(probe, options))
            {
                stream.WriteByte(1);
                stream.Flush(true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (probe is not null)
                try { File.Delete(probe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
