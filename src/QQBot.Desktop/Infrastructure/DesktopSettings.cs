using System.Text.Json;
using System.Text.Json.Serialization;

namespace QQBot.Desktop.Infrastructure;

public sealed class DesktopSettings
{
    public string Theme { get; set; } = "Dark";
    public string Language { get; set; } = "zh-CN";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 19520;
    public string? UnixSocket { get; set; }
    public string ExportDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public int RequestTimeoutSeconds { get; set; } = 30;
    public int LogBufferCapacity { get; set; } = 2000;
    public string ClientLogLevel { get; set; } = "All";
    public bool MinimizeToTray { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QQBot.Desktop", "settings.json");

    public static DesktopSettings Load()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new DesktopSettings()
                : new DesktopSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new DesktopSettings();
        }
    }

    public void Save()
    {
        var path = SettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temporary, path, true);
    }
}
