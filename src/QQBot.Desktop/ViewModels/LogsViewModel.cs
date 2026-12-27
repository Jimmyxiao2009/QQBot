using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class LogEntry(DateTimeOffset time, string level, string source, string account, string message) : ObservableObject
{
    public DateTimeOffset Time { get; } = time;
    public string Timestamp => Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Level { get; } = level;
    public string Source { get; } = source;
    public string Account { get; } = account;
    public string Message { get; } = message;

    public string ToRedactedLine() => $"{Time:O}\t{Level}\t{Source}\t{Account}\t{Redaction.Text(Message)}";

    public static LogEntry FromJson(JsonElement json)
    {
        var timeText = JsonLayer.String(json, "timestamp", "time");
        var time = DateTimeOffset.TryParse(timeText, out var parsed) ? parsed : DateTimeOffset.Now;
        return new LogEntry(time, JsonLayer.String(json, "level", "severity"),
            JsonLayer.String(json, "source", "category"), JsonLayer.String(json, "accountId", "account"),
            Redaction.Text(JsonLayer.String(json, "message", "text", "msg")));
    }
}

public sealed class LogsViewModel : PageViewModel
{
    private readonly Channel<LogEntry> _incoming = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(2048)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private string _levelFilter = string.Empty;
    private string _sourceFilter = string.Empty;
    private string _accountFilter = string.Empty;
    private string _search = string.Empty;
    private bool _isPaused;

    public ObservableCollection<LogEntry> Items { get; } = [];
    public AsyncRelayCommand CopyCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }
    public RelayCommand TogglePauseCommand { get; }
    public RelayCommand ClearCommand { get; }

    public string LevelFilter { get => _levelFilter; set { if (Set(ref _levelFilter, value)) ApplyFilter(); } }
    public string SourceFilter { get => _sourceFilter; set { if (Set(ref _sourceFilter, value)) ApplyFilter(); } }
    public string AccountFilter { get => _accountFilter; set { if (Set(ref _accountFilter, value)) ApplyFilter(); } }
    public string Search { get => _search; set { if (Set(ref _search, value)) ApplyFilter(); } }
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (!Set(ref _isPaused, value)) return;
            OnPropertyChanged(nameof(PauseText));
            OnPropertyChanged(nameof(PauseMessage));
        }
    }
    public string PauseText => Localization.Get(IsPaused ? "Resume" : "Pause");
    public string PauseMessage => Localization.Get(IsPaused ? "LogsPaused" : "LogsResumed");
    public string CountText => $"{Localization.Get("LogCount")}: {Items.Count}/{Math.Clamp(Settings.LogBufferCapacity, 100, 10000)}";

    public LogsViewModel(IMangementClient client, DesktopSettings settings, IDesktopFilePicker files) : base(client)
    {
        Settings = settings;
        Files = files;
        CopyCommand = new(() => _ = CopyAsync(), () => Items.Count > 0);
        ExportCommand = new(() => _ = ExportAsync(), () => Items.Count > 0);
        TogglePauseCommand = new(() => IsPaused = !IsPaused);
        ClearCommand = new(() =>
        {
            Items.Clear();
            while (_incoming.Reader.TryRead(out _)) { }
            OnPropertyChanged(nameof(CountText));
        });
        Client.NotificationReceived += (_, e) =>
        {
            if (e.Method != "log") return;
            try { _incoming.Writer.TryWrite(LogEntry.FromJson(e.Payload)); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* Never let a malformed frame stop UI scheduling. */ }
        };
        _timer.Tick += (_, _) => DrainBatch();
    }

    private DesktopSettings Settings { get; }
    private IDesktopFilePicker Files { get; }

    public override Task StartAsync()
    {
        _timer.Start();
        return Task.CompletedTask;
    }

    public override async Task RefreshAsync()
    {
        await RunAsync(async () =>
        {
            var result = await ManagementApi.QueryLogsAsync(Client, Empty(LevelFilter), Empty(SourceFilter),
                Empty(AccountFilter), Empty(Search), Math.Clamp(Settings.LogBufferCapacity, 100, 5000)).ConfigureAwait(true);
            var entries = JsonLayer.Items(result, "entries", "logs", "items").Select(LogEntry.FromJson);
            foreach (var entry in entries) Append(entry);
            OnPropertyChanged(nameof(CountText));
        });
    }

    private void DrainBatch()
    {
        if (IsPaused) return;
        var processed = 0;
        while (processed++ < 400 && _incoming.Reader.TryRead(out var entry)) Append(entry);
        OnPropertyChanged(nameof(CountText));
    }

    private void Append(LogEntry entry)
    {
        Items.Add(entry);
        var capacity = Math.Clamp(Settings.LogBufferCapacity, 100, 10000);
        if (Items.Count <= capacity) return;
        for (var i = 0; i < Items.Count - capacity; i++) Items.RemoveAt(0);
    }

    private void ApplyFilter()
    {
        // Virtualization remains on the DataGrid; filtering is O(n) over a bounded collection.
        _filterView?.Refresh();
    }

    private DataGridCollectionView? _filterView;

    public DataGridCollectionView FilteredItems
    {
        get
        {
            if (_filterView is not null) return _filterView;
            _filterView = new DataGridCollectionView(Items);
            _filterView.Filter = item => Matches(item as LogEntry);
            return _filterView;
        }
    }

    private bool Matches(LogEntry? entry) => entry is not null &&
        MeetsMinimumLevel(entry.Level) &&
        (string.IsNullOrEmpty(LevelFilter) || entry.Level.Contains(LevelFilter, StringComparison.OrdinalIgnoreCase)) &&
        (string.IsNullOrEmpty(SourceFilter) || entry.Source.Contains(SourceFilter, StringComparison.OrdinalIgnoreCase)) &&
        (string.IsNullOrEmpty(AccountFilter) || entry.Account.Contains(AccountFilter, StringComparison.OrdinalIgnoreCase)) &&
        (string.IsNullOrEmpty(Search) || entry.Message.Contains(Search, StringComparison.OrdinalIgnoreCase));

    private bool MeetsMinimumLevel(string level)
    {
        var minimum = Settings.ClientLogLevel;
        if (string.IsNullOrEmpty(minimum) || minimum == "All") return true;
        return Severity(level) >= Severity(minimum);
    }

    private static int Severity(string level) => level.ToLowerInvariant() switch
    {
        "trace" or "verbose" => 0,
        "debug" => 1,
        "info" or "information" => 2,
        "warn" or "warning" => 3,
        "error" or "fatal" or "critical" => 4,
        _ => 2,
    };

    public void RefreshFilter() => _filterView?.Refresh();

    private async Task CopyAsync()
    {
        var text = string.Join(Environment.NewLine, FilteredItems.Cast<LogEntry>().Select(x => x.ToRedactedLine()));
        var top = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (top?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    private async Task ExportAsync()
    {
        var path = await Files.PickSaveAsync(Localization.Get("Export"), $"qqbot-logs-{DateTime.Now:yyyyMMdd-HHmmss}.log", "log");
        if (path is null) return;
        var text = string.Join(Environment.NewLine, FilteredItems.Cast<LogEntry>().Select(x => x.ToRedactedLine()));
        await File.WriteAllTextAsync(path, text + Environment.NewLine);
        StatusMessage = Localization.Get("ExportSuccess");
    }

    public void Dispose() => _timer.Stop();

    public void ClearBuffer()
    {
        Items.Clear();
        while (_incoming.Reader.TryRead(out _)) { }
        _filterView?.Refresh();
        OnPropertyChanged(nameof(CountText));
    }

    private static string? Empty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
