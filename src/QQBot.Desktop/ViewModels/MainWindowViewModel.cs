using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public sealed class NavigationItem
{
    public NavigationItem(string key, Func<object> factory)
    {
        Key = key;
        Factory = factory;
    }

    public string Key { get; }
    public string Label => Localization.Get(Key);
    public Func<object> Factory { get; }
}

public sealed class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AccountsViewModel _accounts;
    private readonly ConnectionsViewModel _connections;
    private readonly LogsViewModel _logs;
    private readonly ApiDebuggerViewModel _api;
    private readonly SettingsViewModel _settings;
    private object? _currentView;
    private NavigationItem? _selectedNavigation;
    private ManagementConnectionState _connectionState;
    private string _connectionMessage = string.Empty;
    private bool _isBusy;

    public MainWindowViewModel(IMangementClient client, IDesktopDialogs dialogs, IDesktopFilePicker files, DesktopSettings settings)
    {
        Client = client;
        Dialogs = dialogs;
        Overview = new OverviewViewModel(client);
        _accounts = new AccountsViewModel(client, dialogs);
        _connections = new ConnectionsViewModel(client, _accounts);
        _logs = new LogsViewModel(client, settings, files);
        _api = new ApiDebuggerViewModel(client, dialogs);
        _settings = new SettingsViewModel(client, files, dialogs, settings, _logs, _api);
        Navigations =
        [
            new("NavOverview", () => Overview),
            new("NavAccounts", () => _accounts),
            new("NavConnections", () => _connections),
            new("NavLogs", () => _logs),
            new("NavApi", () => _api),
            new("NavSettings", () => _settings),
        ];
        SelectedNavigation = Navigations[0];
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !IsBusy && ConnectionState != ManagementConnectionState.Connected);
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => !IsBusy && ConnectionState != ManagementConnectionState.Disconnected);
        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync, () => ConnectionState == ManagementConnectionState.Connected && !IsBusy);
        Localization.CurrentCultureChanged += OnCultureChanged;
        client.ConnectionStateChanged += OnConnectionStateChanged;
        _connectionState = client.ConnectionState;
    }

    public IMangementClient Client { get; }
    private IDesktopDialogs Dialogs { get; }
    public OverviewViewModel Overview { get; }
    public IReadOnlyList<NavigationItem> Navigations { get; }
    public string Title => Localization.Get("AppTitle");
    public string Endpoint => Client.Endpoint?.ToString() ?? "Unix domain socket";
    public string ConnectionText => Localization.Get(ConnectionState.ToString());
    public bool IsConnected => ConnectionState == ManagementConnectionState.Connected;
    public string ConnectionMessage { get => _connectionMessage; private set => Set(ref _connectionMessage, value); }
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public AsyncRelayCommand ConnectCommand { get; }
    public AsyncRelayCommand DisconnectCommand { get; }
    public AsyncRelayCommand RefreshAllCommand { get; }
    public object? CurrentView
    {
        get => _currentView;
        set { Set(ref _currentView, value); }
    }
    public NavigationItem? SelectedNavigation
    {
        get => _selectedNavigation;
        set
        {
            if (value is null || !Set(ref _selectedNavigation, value)) return;
            CurrentView = value.Factory();
        }
    }

    private ManagementConnectionState ConnectionState
    {
        get => _connectionState;
        set
        {
            _connectionState = value;
            OnPropertyChanged(nameof(ConnectionText));
            OnPropertyChanged(nameof(IsConnected));
            ConnectCommand.RaiseCanExecuteChanged();
            DisconnectCommand.RaiseCanExecuteChanged();
            RefreshAllCommand.RaiseCanExecuteChanged();
        }
    }

    public void Start()
    {
        var settings = DesktopSettings.Load();
        if (Avalonia.Application.Current is not null)
            Avalonia.Application.Current.RequestedThemeVariant = settings.Theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        _ = _logs.StartAsync();
        _ = _api.StartAsync();
        _ = ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        IsBusy = true;
        try
        {
            await Client.ConnectAsync();
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            ConnectionMessage = Redaction.Text(ex.Message);
        }
        finally
        {
            IsBusy = false;
            ConnectCommand.RaiseCanExecuteChanged();
            DisconnectCommand.RaiseCanExecuteChanged();
            RefreshAllCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task DisconnectAsync()
    {
        IsBusy = true;
        try { await Client.DisconnectAsync(); }
        catch (Exception ex) { ConnectionMessage = Redaction.Text(ex.Message); }
        finally { IsBusy = false; }
    }

    public async Task RefreshAllAsync()
    {
        if (Client.ConnectionState != ManagementConnectionState.Connected) return;
        await Overview.RefreshAsync();
        await _accounts.RefreshAsync();
        await _connections.RefreshAsync();
        await _api.RefreshAsync();
        await _logs.RefreshAsync();
    }

    private void OnConnectionStateChanged(object? sender, ManagementConnectionEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ConnectionState = e.State;
            ConnectionMessage = Redaction.Text(e.Message ?? string.Empty);
        });
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(ConnectionText));
            foreach (var item in Navigations) OnPropertyChanged(nameof(NavigationItem.Label));
        });
    }

    public async ValueTask DisposeAsync()
    {
        Client.ConnectionStateChanged -= OnConnectionStateChanged;
        Localization.CurrentCultureChanged -= OnCultureChanged;
        _logs.Dispose();
        _api.Dispose();
        _accounts.Dispose();
        await Client.DisposeAsync();
    }
}
