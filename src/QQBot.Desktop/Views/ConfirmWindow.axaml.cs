using Avalonia.Controls;
using Avalonia.Interactivity;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.Views;

public partial class ConfirmWindow : Window
{
    public bool Confirmed { get; private set; }
    public string Action { get; }
    public string Description { get; }
    public string TypedAction { get; set; } = string.Empty;
    public string Error => Localization.Get("ConfirmMismatch");

    public ConfirmWindow(string title, string action, string target)
    {
        Action = action;
        Description = string.Format(Localization.Get("ConfirmDescription"), action, target);
        Title = title;
        InitializeComponent();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    private void Confirm_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.Equals(TypedAction.Trim(), Action, StringComparison.Ordinal)) return;
        Confirmed = true;
        Close();
    }
}
