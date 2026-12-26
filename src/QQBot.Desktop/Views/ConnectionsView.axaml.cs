using Avalonia.Controls;
using Avalonia.Interactivity;
using System.ComponentModel;
using QQBot.Desktop.ViewModels;

namespace QQBot.Desktop.Views;

public partial class ConnectionsView : UserControl
{
    public ConnectionsView() => InitializeComponent();

    private ConnectionsViewModel? _subscribed;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribed is not null) _subscribed.PropertyChanged -= OnEditorChanged;
        _subscribed = DataContext as ConnectionsViewModel;
        if (_subscribed is not null) _subscribed.PropertyChanged += OnEditorChanged;
        if (sender is PasswordBox box) box.Password = string.Empty;
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionsViewModel.Editor) && this.FindControl<PasswordBox>("AccessTokenBox") is { } box)
            box.Password = string.Empty;
    }

    private void AccessToken_PasswordChanged(object? sender, EventArgs e)
    {
        if (DataContext is ConnectionsViewModel viewModel && sender is PasswordBox box)
            viewModel.Editor.AccessToken = box.Password;
    }
}
