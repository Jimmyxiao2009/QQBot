using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Avalonia.Threading;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class ApiInvocation : ObservableObject
{
    public ApiInvocation(string accountId, string action, string parameters, bool success, string elapsed, DateTimeOffset time)
    {
        AccountId = accountId;
        Action = action;
        Parameters = parameters;
        Success = success;
        Elapsed = elapsed;
        Timestamp = time.ToLocalTime().ToString("T");
    }

    public string AccountId { get; }
    public string Action { get; }
    public string Parameters { get; }
    public bool Success { get; }
    public string Elapsed { get; }
    public string Timestamp { get; }
}

public sealed class ApiDebuggerViewModel : PageViewModel
{
    private static readonly HashSet<string> DangerousActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "set_group_kick", "set_group_ban", "set_group_leave", "delete_msg", "set_friend_add_request",
        "set_group_add_request", "set_group_card", "set_group_whole_ban", "set_group_admin",
        "set_group_name", "set_group_portrait", "send_group_notice", "delete_group_notice",
    };

    private string _accountId = string.Empty;
    private string _action = "get_login_info";
    private string _parameters = "{}";
    private string _result = string.Empty;
    private string _elapsed = "—";
    private string _selectedEvent = string.Empty;
    private readonly Channel<string> _events = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly DispatcherTimer _eventTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    public ObservableCollection<string> AccountIds { get; } = [];
    public ObservableCollection<ApiInvocation> History { get; } = [];
    public AsyncRelayCommand InvokeCommand { get; }
    public AsyncRelayCommand RefreshAccountsCommand { get; }
    public RelayCommand ClearCommand { get; }

    public string AccountId { get => _accountId; set => Set(ref _accountId, value); }
    public string Action { get => _action; set => Set(ref _action, value); }
    public string Parameters { get => _parameters; set => Set(ref _parameters, value); }
    public string Result { get => _result; private set => Set(ref _result, value); }
    public string Elapsed { get => _elapsed; private set => Set(ref _elapsed, value); }
    public string SelectedEvent { get => _selectedEvent; private set => Set(ref _selectedEvent, value); }
    public string AccountIdPlaceholder => Localization.Get("NoAccounts");

    public ApiDebuggerViewModel(IMangementClient client, IDesktopDialogs dialogs) : base(client)
    {
        Dialogs = dialogs;
        InvokeCommand = new(() => RunAsync(InvokeCoreAsync, "OperationSuccess"));
        RefreshAccountsCommand = new(RefreshAccountsAsync, () => IsConnected && !IsBusy);
        ClearCommand = new(() =>
        {
            Result = SelectedEvent = string.Empty;
            Elapsed = "—";
            History.Clear();
        }, () => !IsBusy);
        Client.NotificationReceived += (_, e) =>
        {
            if (e.Method != "onebot.event") return;
            var json = Redaction.Json(JsonLayer.Pretty(e.Payload));
            _events.Writer.TryWrite(json);
        };
        _eventTimer.Tick += (_, _) =>
        {
            var count = 0;
            while (count++ < 100 && _events.Reader.TryRead(out var json)) SelectedEvent = json;
        };
    }

    private IDesktopDialogs Dialogs { get; }

    public override Task StartAsync()
    {
        _eventTimer.Start();
        return RefreshAccountsAsync();
    }

    public override async Task RefreshAsync() => await RefreshAccountsAsync();

    public async Task RefreshAccountsAsync()
    {
        if (!IsConnected) return;
        try
        {
            var accounts = await ManagementApi.AccountsAsync(Client).ConfigureAwait(true);
            AccountIds.Clear();
            foreach (var account in accounts) AccountIds.Add(JsonLayer.String(account, "id", "accountId"));
            if (AccountIds.Count > 0 && !AccountIds.Contains(AccountId)) AccountId = AccountIds[0];
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    private async Task InvokeCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(AccountId))
            throw new InvalidOperationException(Localization.Get("NoAccounts"));
        var action = Action.Trim();
        if (string.IsNullOrWhiteSpace(action)) throw new InvalidOperationException("API action is required.");
        JsonElement parameters;
        try
        {
            parameters = JsonSerializer.Deserialize<JsonElement>(Parameters);
            if (parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                throw new JsonException("Parameters must be a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("Invalid JSON parameters: " + ex.Message);
        }

        string? confirm = null;
        if (DangerousActions.Contains(action))
        {
            var confirmed = await Dialogs.ConfirmDangerousAsync(Localization.Get("DangerousAction"), action, AccountId)
                .ConfigureAwait(true);
            if (!confirmed)
            {
                Result = Localization.Get("Cancel");
                return;
            }
            confirm = action;
            var map = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Parameters) ?? [];
            map["confirm"] = JsonSerializer.SerializeToElement(confirm);
            parameters = JsonSerializer.SerializeToElement(map);
        }

        var watch = Stopwatch.StartNew();
        try
        {
            var response = await ManagementApi.InvokeAsync(Client, AccountId, action, parameters, confirm).ConfigureAwait(true);
            Result = Redaction.Json(JsonLayer.Pretty(response));
            AddHistory(true, watch.Elapsed);
        }
        catch (Exception ex)
        {
            Result = Redaction.Text(ex.Message);
            AddHistory(false, watch.Elapsed);
            throw;
        }
        finally
        {
            Elapsed = $"{watch.Elapsed.TotalMilliseconds:0.0} ms";
        }
    }

    private void AddHistory(bool success, TimeSpan elapsed)
    {
        History.Insert(0, new ApiInvocation(AccountId, Action, Redaction.Json(Parameters), success,
            $"{elapsed.TotalMilliseconds:0.0} ms", DateTimeOffset.Now));
        while (History.Count > 50) History.RemoveAt(History.Count - 1);
    }

    protected override void ClearWhenDisconnected()
    {
        AccountIds.Clear();
        AccountId = string.Empty;
        Result = SelectedEvent = string.Empty;
        History.Clear();
    }

    public void ClearHistory() => History.Clear();

    public void Dispose() => _eventTimer.Stop();
}
