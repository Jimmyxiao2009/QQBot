using System.Collections.ObjectModel;
using Avalonia.Threading;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class ConnectionsViewModel : PageViewModel
{
    public ObservableCollection<ConnectionEdit> Items { get; } = [];
    public ObservableCollection<string> AccountIds { get; } = [];
    public ConnectionEdit Editor { get; private set; } = NewEditor();
    public ConnectionEdit? SelectedConnection { get; set; }
    public static IReadOnlyList<string> TransportKinds { get; } = ["http", "forward", "reverse", "post"];
    public RelayCommand NewCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand LifecycleCommand { get; }
    public RelayCommand EditCommand { get; }

    public ConnectionsViewModel(IMangementClient client, AccountsViewModel accounts) : base(client)
    {
        Accounts = accounts;
        accounts.Items.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(SyncAccounts);
        NewCommand = new RelayCommand(() => { Editor = NewEditor(); }, () => !IsBusy);
        SaveCommand = new AsyncRelayCommand(
            () => RunAsync(async () =>
            {
                if (string.IsNullOrWhiteSpace(Editor.Target))
                    throw new InvalidOperationException(Localization.Get("Target") + " is required.");
                if (string.IsNullOrWhiteSpace(Editor.AccountId))
                    throw new InvalidOperationException(Localization.Get("BoundAccount") + " is required.");
                await ManagementApi.SaveConnectionAsync(Client, Editor).ConfigureAwait(true);
                await LoadAsync().ConfigureAwait(true);
                Editor = NewEditor();
            }, "OperationSuccess"),
            () => IsConnected && !IsBusy);
        LifecycleCommand = new(parameter => _ = LifecycleAsync(parameter as string), () => IsConnected && !IsBusy);
        EditCommand = new(parameter =>
        {
            if (parameter is ConnectionEdit item) Edit(item);
        }, () => !IsBusy);
        Client.NotificationReceived += (_, e) =>
        {
            if (e.Method != "connection.state") return;
            var id = JsonLayer.String(e.Payload, "connectionId", "id");
            var status = JsonLayer.String(e.Payload, "status", "state");
            var error = JsonLayer.String(e.Payload, "error", "lastError");
            Dispatcher.UIThread.Post(() =>
            {
                var item = Items.FirstOrDefault(x => x.Id == id);
                if (item is null) return;
                item.Status = status;
                item.Error = error;
            });
        };
    }

    private AccountsViewModel Accounts { get; }

    private void SyncAccounts()
    {
        AccountIds.Clear();
        foreach (var account in Accounts.Items) AccountIds.Add(account.Id);
    }

    public void Edit(ConnectionEdit item)
    {
        Editor = new ConnectionEdit
        {
            Id = item.Id,
            Kind = item.Kind,
            Target = item.Target,
            AccountId = item.AccountId,
            Enabled = item.Enabled,
            Status = item.Status,
            Error = item.Error,
        };
    }

    public override Task StartAsync() => RefreshAsync();

    public override async Task RefreshAsync()
        => await RunAsync(LoadAsync);

    private async Task LoadAsync()
    {
        SyncAccounts();
        var connections = await ManagementApi.ConnectionsAsync(Client).ConfigureAwait(true);
        Items.Clear();
        foreach (var item in connections) Items.Add(ConnectionEdit.FromJson(item));
    }

    private async Task LifecycleAsync(string? operation)
    {
        var selected = SelectedConnection ?? Items.FirstOrDefault();
        if (selected is null || operation is null) return;
        var method = operation == "start" ? "connections.start" : "connections.stop";
        await RunAsync(async () =>
        {
            await ManagementApi.ConnectionCommandAsync(Client, method, selected.Id).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        }, "OperationSuccess");
    }

    protected override void ClearWhenDisconnected()
    {
        Items.Clear();
        AccountIds.Clear();
        Editor = NewEditor();
    }

    private static ConnectionEdit NewEditor() => new() { Kind = "http", Enabled = true };
}
