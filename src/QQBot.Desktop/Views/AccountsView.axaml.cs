using Avalonia.Controls;
using Avalonia.Interactivity;
using System.ComponentModel;
using QQBot.Desktop.ViewModels;

namespace QQBot.Desktop.Views;

public partial class AccountsView : UserControl
{
    public AccountsView() => InitializeComponent();

    private AccountsViewModel? _subscribed;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribed is not null) _subscribed.PropertyChanged -= OnCredentialChanged;
        _subscribed = DataContext as AccountsViewModel;
        if (_subscribed is not null) _subscribed.PropertyChanged += OnCredentialChanged;
    }

    private void OnCredentialChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AccountsViewModel.Credential) && _subscribed?.Credential.Length == 0 &&
            this.FindControl<TextBox>("CredentialBox") is { } box)
            box.Text = string.Empty;
    }

    private void Credential_PasswordChanged(object? sender, TextChangedEventArgs e)
    {
        if (DataContext is AccountsViewModel viewModel && sender is TextBox box)
            viewModel.Credential = box.Text ?? string.Empty;
    }
}
