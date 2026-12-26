using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class AccountItem(JsonElement json) : ObservableObject
{
    public string Id { get; } = JsonLayer.String(json, "id", "accountId");
    public string DisplayName { get; } = JsonLayer.String(json, "displayName", "name");
    public string Uin { get; } = JsonLayer.String(json, "uin");
    public string Status { get; private set; } = JsonLayer.String(json, "status", "state");
    public string Error { get; private set; } = JsonLayer.String(json, "error", "lastError");
    public bool Enabled { get; } = JsonLayer.Bool(json, true, "enabled");

    public void Update(JsonElement state)
    {
        var status = JsonLayer.String(state, "status", "state");
        if (!string.IsNullOrEmpty(status)) Status = status;
        var hasError = JsonLayer.Property(state, "error", "lastError").ValueKind != JsonValueKind.Undefined;
        var error = JsonLayer.String(state, "error", "lastError");
        if (hasError) Error = error;
    }
}

public sealed class AccountsViewModel : PageViewModel
{
    private string _newId = string.Empty;
    private string _newDisplayName = string.Empty;
    private string _newUin = string.Empty;
    private string _credential = string.Empty;
    private bool _newEnabled = true;
    private Bitmap? _qrImage;
    private string _qrStatus = string.Empty;
    private string _qrMessage = string.Empty;
    private string _qrExpiresAt = string.Empty;
    private AccountItem? _selectedAccount;

    public ObservableCollection<AccountItem> Items { get; } = [];
    public AsyncRelayCommand AddCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand LifecycleCommand { get; }

    public string NewId { get => _newId; set => Set(ref _newId, value); }
    public string NewDisplayName { get => _newDisplayName; set => Set(ref _newDisplayName, value); }
    public string NewUin { get => _newUin; set => Set(ref _newUin, value); }
    public string Credential { get => _credential; set => Set(ref _credential, value); }
    public bool NewEnabled { get => _newEnabled; set => Set(ref _newEnabled, value); }
    public Bitmap? QrImage { get => _qrImage; private set => Set(ref _qrImage, value); }
    public bool HasQrImage => QrImage is not null;
    public string QrStatus { get => _qrStatus; private set => Set(ref _qrStatus, value); }
    public string QrMessage { get => _qrMessage; private set => Set(ref _qrMessage, value); }
    public string QrExpiresAt { get => _qrExpiresAt; private set => Set(ref _qrExpiresAt, value); }
    public AccountItem? SelectedAccount { get => _selectedAccount; set => Set(ref _selectedAccount, value); }

    public AccountsViewModel(IMangementClient client, IDesktopDialogs dialogs) : base(client)
    {
        Dialogs = dialogs;
        AddCommand = new AsyncRelayCommand(() => RunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(NewId))
                throw new InvalidOperationException(Localization.Get("AccountId") + " is required.");
            await ManagementApi.AddAccountAsync(Client, NewId.Trim(), NewDisplayName.Trim(), NewUin.Trim(),
                string.IsNullOrEmpty(Credential) ? null : Credential, NewEnabled).ConfigureAwait(true);
            NewId = NewDisplayName = NewUin = Credential = string.Empty;
            NewEnabled = true;
            await LoadAsync().ConfigureAwait(true);
        }, "AccountAdded"));
        RemoveCommand = new(() => _ = RemoveAsync(), () => IsConnected && !IsBusy);
        LifecycleCommand = new(parameter => _ = LifecycleAsync(parameter as string), () => IsConnected && !IsBusy);
        Client.NotificationReceived += OnNotification;
    }

    private IDesktopDialogs Dialogs { get; }

    public override Task StartAsync() => RefreshAsync();

    public override async Task RefreshAsync()
        => await RunAsync(LoadAsync);

    private async Task LoadAsync()
    {
        var accounts = await ManagementApi.AccountsAsync(Client).ConfigureAwait(true);
        Items.Clear();
        foreach (var account in accounts) Items.Add(new AccountItem(account));
    }

    private async Task RemoveAsync()
    {
        var selected = SelectedAccount ?? Items.FirstOrDefault();
        if (selected is null) return;
        var confirmed = await Dialogs.ConfirmDangerousAsync(Localization.Get("Remove"), "remove", selected.Id);
        if (!confirmed) return;
        await RunAsync(async () =>
        {
            await ManagementApi.RemoveAccountAsync(Client, selected.Id).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        }, "AccountRemoved");
    }

    private async Task LifecycleAsync(string? operation)
    {
        var selected = SelectedAccount ?? Items.FirstOrDefault();
        if (selected is null || operation is null) return;
        var method = operation switch
        {
            "login" => "accounts.login",
            "start" or "restore" => "accounts.login",
            "stop" => "accounts.logout",
            "logout" => "accounts.logout",
            "reconnect" => "accounts.reconnect",
            _ => throw new InvalidOperationException("Unknown account command."),
        };
        await RunAsync(async () =>
        {
            var response = await ManagementApi.AccountCommandAsync(Client, method, selected.Id, operation is "start" or "restore").ConfigureAwait(true);
            ApplyChallenge(response);
            if (operation is "start" or "restore") await LoadAsync().ConfigureAwait(true);
        }, "AccountCommandSent");
    }

    private void OnNotification(object? sender, ManagementNotificationEventArgs e)
    {
        if (e.Method == "account.login-challenge")
        {
            Dispatcher.UIThread.Post(() =>
            {
                ApplyChallenge(e.Payload);
            });
        }
        else if (e.Method == "account.state")
        {
            var id = JsonLayer.String(e.Payload, "accountId");
            Dispatcher.UIThread.Post(() => Items.FirstOrDefault(x => x.Id == id)?.Update(e.Payload));
        }
    }

    private void ApplyChallenge(JsonElement payload)
    {
        var challenge = JsonLayer.Property(payload, "challenge");
        if (challenge.ValueKind != JsonValueKind.Undefined) payload = challenge;
        var accountId = JsonLayer.String(payload, "accountId");
        var stage = JsonLayer.String(payload, "stage");
        var message = JsonLayer.String(payload, "message");
        var expiresAt = JsonLayer.String(payload, "expiresAt");
        QrStatus = string.IsNullOrEmpty(accountId) ? stage : $"{accountId} · {stage}";
        QrMessage = message;
        QrExpiresAt = expiresAt;
        var pngBase64 = JsonLayer.String(payload, "qrCodePngBase64");
        if (string.IsNullOrWhiteSpace(pngBase64))
        {
            ClearQrImage();
            return;
        }
        try
        {
            var bytes = Convert.FromBase64String(pngBase64);
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new Bitmap(stream);
            QrImage?.Dispose();
            QrImage = bitmap;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or NotSupportedException)
        {
            ClearQrImage();
            QrMessage = string.IsNullOrEmpty(QrMessage) ? Localization.Get("QrUnavailable") : QrMessage;
        }
        OnPropertyChanged(nameof(HasQrImage));
    }

    private void ClearQrImage()
    {
        QrImage?.Dispose();
        QrImage = null;
        OnPropertyChanged(nameof(HasQrImage));
    }

    protected override void ClearWhenDisconnected()
    {
        Items.Clear();
        ClearQrImage();
        QrStatus = QrMessage = QrExpiresAt = string.Empty;
    }

    public void Dispose() => ClearQrImage();
}
