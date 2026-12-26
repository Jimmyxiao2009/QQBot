using System.Text.Json;
using Avalonia.Threading;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    private bool _isBusy;
    private string _error = string.Empty;
    private bool _isConnected;

    protected PageViewModel(IMangementClient client)
    {
        Client = client;
        _isConnected = client.ConnectionState == ManagementConnectionState.Connected;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy && IsConnected);
        client.ConnectionStateChanged += (_, e) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsConnected = e.State == ManagementConnectionState.Connected;
                if (!IsConnected) ClearWhenDisconnected();
                RefreshCommand.RaiseCanExecuteChanged();
            });
        };
    }

    protected IMangementClient Client { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public string Error { get => _error; set => Set(ref _error, value); }
    public bool IsConnected { get => _isConnected; private set => Set(ref _isConnected, value); }

    protected virtual void ClearWhenDisconnected() { }

    public virtual Task StartAsync() => Task.CompletedTask;

    public abstract Task RefreshAsync();

    protected async Task RunAsync(Func<Task> action, string? successKey = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = string.Empty;
        try
        {
            await action().ConfigureAwait(true);
            if (successKey is not null) StatusMessage = Localization.Get(successKey);
        }
        catch (Exception ex)
        {
            var message = ex is ManagementRpcException or InvalidOperationException or JsonException or IOException
                ? ex.Message : Localization.Get("Error") + ": " + ex.Message;
            Error = Redaction.Text(message);
        }
        finally
        {
            IsBusy = false;
            RefreshCommand.RaiseCanExecuteChanged();
        }
    }

    private string _statusMessage = string.Empty;
    public string StatusMessage { get => _statusMessage; set => Set(ref _statusMessage, value); }
}
