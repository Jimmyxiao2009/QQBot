using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Ipc;
using QQBot.Desktop.Services;
using QQBot.Desktop.ViewModels;

namespace QQBot.Desktop;

public partial class App : Application
{
    private readonly ManagementIpcClient.ConnectionOptions _options;
    private readonly IManagementRuntime? _runtime;

    public App() : this(new ManagementIpcClient.ConnectionOptions()) { }

    public App(ManagementIpcClient.ConnectionOptions options) => _options = options;

    internal App(IManagementRuntime runtime)
    {
        _runtime = runtime;
        _options = runtime.Options;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Localization.ApplyLanguage(DesktopSettings.Load().Language);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = DesktopSettings.Load();
            var runtime = _runtime ?? new ManagementRuntime(_options, settings);
            var client = runtime.Client;
            var main = new MainWindowViewModel(client, new DesktopDialogs(), new DesktopFilePicker(), settings);
            desktop.MainWindow = new Views.MainWindow { DataContext = main };
            main.Start();
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.ShutdownRequested += async (_, _) =>
            {
                await main.DisposeAsync();
                await runtime.DisposeAsync();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

}

public interface IManagementRuntime : IAsyncDisposable
{
    IMangementClient Client { get; }
    ManagementIpcClient.ConnectionOptions Options { get; }
}

internal sealed class ManagementRuntime : IManagementRuntime
{
    private readonly DesktopSettings _settings;

    public ManagementRuntime(ManagementIpcClient.ConnectionOptions options, DesktopSettings settings)
    {
        Options = options;
        _settings = settings;
        Client = new ManagementIpcClient(options);
    }

    public IMangementClient Client { get; private set; }
    public ManagementIpcClient.ConnectionOptions Options { get; }

    public async ValueTask DisposeAsync()
    {
        _settings.Save();
        await Client.DisposeAsync();
    }
}
