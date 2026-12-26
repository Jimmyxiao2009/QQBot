using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class OverviewViewModel : PageViewModel
{
    public OverviewViewModel(IMangementClient client) : base(client)
    {
        client.NotificationReceived += (_, e) =>
        {
            if (e.Method != "metrics") return;
            Dispatcher.UIThread.Post(() => ApplyMetrics(e.Payload));
        };
    }

    private string _hostVersion = "—";
    private string _uptime = "—";
    private string _lastUpdated = "—";
    private int _accounts;
    private int _online;
    private int _connections;
    private int _apiCalls;
    private int _errors;
    private string _eventsPerMinute = "—";
    private string _memory = "—";
    private string _summaryJson = string.Empty;

    public string HostVersion { get => _hostVersion; private set => Set(ref _hostVersion, value); }
    public string Uptime { get => _uptime; private set => Set(ref _uptime, value); }
    public string LastUpdated { get => _lastUpdated; private set => Set(ref _lastUpdated, value); }
    public int Accounts { get => _accounts; private set => Set(ref _accounts, value); }
    public int Online { get => _online; private set => Set(ref _online, value); }
    public int Connections { get => _connections; private set => Set(ref _connections, value); }
    public int ApiCalls { get => _apiCalls; private set => Set(ref _apiCalls, value); }
    public int Errors { get => _errors; private set => Set(ref _errors, value); }
    public string EventsPerMinute { get => _eventsPerMinute; private set => Set(ref _eventsPerMinute, value); }
    public string Memory { get => _memory; private set => Set(ref _memory, value); }
    public string SummaryJson { get => _summaryJson; private set => Set(ref _summaryJson, value); }

    protected override void ClearWhenDisconnected()
    {
        HostVersion = Uptime = LastUpdated = EventsPerMinute = Memory = "—";
        Accounts = Online = Connections = ApiCalls = Errors = 0;
        SummaryJson = string.Empty;
    }

    public override async Task RefreshAsync()
    {
        await RunAsync(async () =>
        {
            var snapshot = await ManagementApi.SnapshotAsync(Client).ConfigureAwait(true);
            var metrics = JsonLayer.Property(snapshot, "metrics");
            HostVersion = JsonLayer.String(snapshot, "version", "hostVersion");
            var uptime = JsonLayer.Property(snapshot, "uptime", "uptimeSeconds");
            if (uptime.ValueKind == JsonValueKind.Number && uptime.TryGetDouble(out var seconds))
                Uptime = TimeSpan.FromSeconds(seconds).ToString(@"d\d\ hh\:mm\:ss", CultureInfo.CurrentCulture);
            Accounts = JsonLayer.Items(snapshot, "accounts", "accountSummaries").Length;
            Online = JsonLayer.Items(snapshot, "accounts", "accountSummaries")
                .Count(x =>
                {
                    var status = JsonLayer.String(x, "status", "state");
                    return status.Contains("online", StringComparison.OrdinalIgnoreCase) || status.Contains("在线", StringComparison.Ordinal);
                });
            Connections = JsonLayer.Items(snapshot, "connections", "connectionSummaries").Length;
            ApplyMetrics(metrics);
            LastUpdated = DateTimeOffset.Now.ToString("T", CultureInfo.CurrentCulture);
            SummaryJson = Redaction.Json(JsonLayer.Pretty(snapshot));
        });
    }

    private void ApplyMetrics(JsonElement metrics)
    {
        if (metrics.ValueKind != JsonValueKind.Object) return;
        ApiCalls = JsonLayer.Int(metrics, ApiCalls, "apiCalls", "totalApiCalls");
        Errors = JsonLayer.Int(metrics, Errors, "errors", "errorCount");
        EventsPerMinute = JsonLayer.String(metrics, "eventsPerMinute");
        var bytes = JsonLayer.Property(metrics, "memoryBytes", "workingSetBytes");
        if (bytes.ValueKind == JsonValueKind.Number && bytes.TryGetInt64(out var value))
            Memory = $"{value / (1024.0 * 1024.0):0.0} MiB";
    }
}
