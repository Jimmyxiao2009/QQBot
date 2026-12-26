using System.Text;
using System.Text.Json;
using QQBot.Host.Events;

namespace QQBot.Cli;

public sealed class CliOutput(TextWriter writer, bool json)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public void Result(object value) => Write(new { ok = true, result = value });

    public void Error(string code, string message)
    {
        if (json) Write(new { ok = false, error = new { code, message } });
        else writer.WriteLine($"error: {message}");
    }

    public void Log(HostRuntimeLog entry)
    {
        if (json) Write(new { ok = true, type = "log", log = entry });
        else writer.WriteLine($"{entry.TimestampUtc:O} {entry.Level,-5} {entry.Category}: {entry.Message}");
    }

    private void Write(object value)
    {
        var line = JsonSerializer.Serialize(value, Json);
        writer.WriteLine(line);
        writer.Flush();
    }
}

public sealed record HostRuntimeLog(DateTimeOffset TimestampUtc, string Level, string Category, string Message);

public static class LogProjection
{
    public static HostRuntimeLog FromLogEvent(LogHostEvent hostEvent)
    {
        var entry = hostEvent.Entry;
        return new HostRuntimeLog(entry.TimestampUtc, entry.Level, entry.Category, entry.Message);
    }
}
