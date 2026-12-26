using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    private string _theme;
    private string _language;
    private string _host;
    private int _port;
    private string? _unixSocket;
    private int _timeout;
    private string _exportDirectory;
    private int _logBuffer;
    private string _clientLogLevel;

    public string ClientVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0-alpha.1";
    public static IReadOnlyList<string> ThemeKinds { get; } = ["Dark", "Light"];
    public static IReadOnlyList<string> LanguageKinds { get; } = ["zh-CN", "en"];
    public static IReadOnlyList<string> LogLevelKinds { get; } = ["All", "Debug", "Info", "Warning", "Error"];
    public string Theme { get => _theme; set => Set(ref _theme, value); }
    public string Language { get => _language; set => Set(ref _language, value); }
    public string Host { get => _host; set => Set(ref _host, value); }
    public int Port { get => _port; set => Set(ref _port, value); }
    public string? UnixSocket { get => _unixSocket; set => Set(ref _unixSocket, value); }
    public int TimeoutSeconds { get => _timeout; set => Set(ref _timeout, value); }
    public string ExportDirectory { get => _exportDirectory; set => Set(ref _exportDirectory, value); }
    public int LogBuffer { get => _logBuffer; set => Set(ref _logBuffer, value); }
    public string ClientLogLevel { get => _clientLogLevel; set => Set(ref _clientLogLevel, value); }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand BrowseCommand { get; }
    public AsyncRelayCommand ClearCacheCommand { get; }
    public AsyncRelayCommand ExportSettingsCommand { get; }
    public AsyncRelayCommand ImportSettingsCommand { get; }
    public AsyncRelayCommand ValidateHostCommand { get; }
    public AsyncRelayCommand ExportHostCommand { get; }

    public SettingsViewModel(IMangementClient client, IDesktopFilePicker files, IDesktopDialogs dialogs,
        DesktopSettings settings, LogsViewModel logs, ApiDebuggerViewModel api) : base(client)
    {
        _theme = settings.Theme;
        _language = settings.Language;
        _host = settings.Host;
        _port = settings.Port;
        _unixSocket = settings.UnixSocket;
        _timeout = settings.RequestTimeoutSeconds;
        _exportDirectory = settings.ExportDirectory;
        _logBuffer = settings.LogBufferCapacity;
        _clientLogLevel = settings.ClientLogLevel;
        Files = files;
        Dialogs = dialogs;
        Settings = settings;
        Logs = logs;
        Api = api;
        SaveCommand = new(() => RunAsync(() =>
        {
            ApplySettings();
            return Task.CompletedTask;
        }, "SettingsSaved"));
        BrowseCommand = new(async () =>
        {
            var path = await Files.PickDirectoryAsync(Localization.Get("ExportDirectory"));
            if (path is not null) ExportDirectory = path;
        }, () => !IsBusy);
        ClearCacheCommand = new(() => RunAsync(() =>
        {
            Logs.ClearBuffer();
            Api.ClearHistory();
            return Task.CompletedTask;
        }, "CacheCleared"));
        ExportSettingsCommand = new(() => RunAsync(ExportSettingsAsync), () => !IsBusy);
        ImportSettingsCommand = new(() => RunAsync(ImportSettingsAsync), () => !IsBusy);
        ValidateHostCommand = new(() => RunAsync(async () =>
        {
            var result = await ManagementApi.ValidateConfigAsync(Client).ConfigureAwait(true);
            StatusMessage = Redaction.Json(JsonLayer.Pretty(result));
        }), () => IsConnected);
        ExportHostCommand = new(() => RunAsync(ExportHostAsync), () => IsConnected);
    }

    private IDesktopFilePicker Files { get; }
    private IDesktopDialogs Dialogs { get; }
    private DesktopSettings Settings { get; }
    private LogsViewModel Logs { get; }
    private ApiDebuggerViewModel Api { get; }

    public override Task RefreshAsync() => Task.CompletedTask;

    private async Task ExportSettingsAsync()
    {
        var path = await Files.PickSaveAsync(Localization.Get("Export"), "qqbot-desktop-settings.json", "json").ConfigureAwait(true);
        if (path is null) return;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true }));
        StatusMessage = Localization.Get("ExportSuccess");
    }

    private async Task ImportSettingsAsync()
    {
        var path = await Files.PickOpenAsync(Localization.Get("Import"), "json").ConfigureAwait(true);
        if (path is null) return;
        var imported = JsonSerializer.Deserialize<DesktopSettings>(await File.ReadAllTextAsync(path).ConfigureAwait(true),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid desktop settings file.");
        Theme = imported.Theme;
        Language = imported.Language;
        Host = imported.Host;
        Port = imported.Port;
        UnixSocket = imported.UnixSocket;
        TimeoutSeconds = imported.RequestTimeoutSeconds;
        ExportDirectory = imported.ExportDirectory;
        LogBuffer = imported.LogBufferCapacity;
        ClientLogLevel = imported.ClientLogLevel;
        ApplySettings();
        StatusMessage = Localization.Get("SettingsImported");
    }

    private async Task ExportHostAsync()
    {
        var result = await ManagementApi.ExportConfigAsync(Client).ConfigureAwait(true);
        var path = await Files.PickSaveAsync(Localization.Get("Export"), "qqbot-host-config.json", "json").ConfigureAwait(true);
        if (path is null) return;
        await File.WriteAllTextAsync(path, Redaction.Json(JsonLayer.Pretty(result)));
        StatusMessage = Localization.Get("ExportSuccess");
    }

    private void ApplySettings()
    {
        Settings.Theme = Theme == "Light" ? "Light" : "Dark";
        Settings.Language = Language == "en" ? "en" : "zh-CN";
        Settings.Host = Host.Trim();
        Settings.Port = Math.Clamp(Port, 1, 65535);
        Settings.UnixSocket = string.IsNullOrWhiteSpace(UnixSocket) ? null : UnixSocket.Trim();
        Settings.RequestTimeoutSeconds = Math.Clamp(TimeoutSeconds, 1, 300);
        Settings.ExportDirectory = ExportDirectory;
        Settings.LogBufferCapacity = Math.Clamp(LogBuffer, 100, 10000);
        Settings.ClientLogLevel = LogLevelKinds.Contains(ClientLogLevel) ? ClientLogLevel : "All";
        Logs.RefreshFilter();
        Settings.Save();
        Localization.ApplyLanguage(Settings.Language);
        if (Application.Current is not null)
            Application.Current.RequestedThemeVariant = Settings.Theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
    }
}
