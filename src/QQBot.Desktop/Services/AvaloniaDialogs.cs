using Avalonia.Controls;
using Avalonia.Platform.Storage;
using QQBot.Desktop.Views;
using QQBot.Desktop.ViewModels;

namespace QQBot.Desktop.Services;

public interface IDesktopDialogs
{
    Task<bool> ConfirmDangerousAsync(string title, string action, string target, CancellationToken cancellationToken = default);
    Task AlertAsync(string title, string message);
}

public sealed class DesktopDialogs : IDesktopDialogs
{
    public Task<bool> ConfirmDangerousAsync(string title, string action, string target, CancellationToken cancellationToken = default)
    {
        var window = new ConfirmWindow(title, action, target);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => completion.TrySetResult(window.Confirmed);
        window.Show();
        return completion.Task.WaitAsync(cancellationToken);
    }

    public Task AlertAsync(string title, string message)
    {
        var window = new Window
        {
            Title = title,
            Width = 460,
            Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new Button { Content = Services.Localization.Get("Close"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right },
                },
            },
        };
        if (window.Content is StackPanel panel && panel.Children[^1] is Button close)
            close.Click += (_, _) => window.Close();
        window.Show();
        return Task.CompletedTask;
    }
}

public interface IDesktopFilePicker
{
    Task<string?> PickDirectoryAsync(string title);
    Task<string?> PickSaveAsync(string title, string suggestedName, string extension);
    Task<string?> PickOpenAsync(string title, params string[] extensions);
}

public sealed class DesktopFilePicker : IDesktopFilePicker
{
    private static Avalonia.Controls.TopLevel? TopLevel =>
        (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public async Task<string?> PickDirectoryAsync(string title)
    {
        var files = await TopLevel!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveAsync(string title, string suggestedName, string extension)
    {
        var file = await TopLevel!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickOpenAsync(string title, params string[] extensions)
    {
        var files = await TopLevel!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = extensions.Length == 0 ? null : new[]
            {
                new FilePickerFileType("QQBot") { Patterns = extensions.Select(x => "*." + x).ToArray() },
            },
        });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }
}
