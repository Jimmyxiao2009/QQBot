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
        if (sender is TextBox box) box.Text = string.Empty;
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionsViewModel.Editor) && this.FindControl<TextBox>("AccessTokenBox") is { } box)
            box.Text = string.Empty;
    }

    private void AccessToken_PasswordChanged(object? sender, TextChangedEventArgs e)
    {
        if (DataContext is ConnectionsViewModel viewModel && sender is TextBox box)
            viewModel.Editor.AccessToken = box.Text ?? string.Empty;
    }
}
