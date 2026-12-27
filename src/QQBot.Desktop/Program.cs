using Avalonia;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Ipc;

namespace QQBot.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var settings = DesktopSettings.Load();
        var options = ManagementIpcClient.ConnectionOptions.FromArguments(args, settings);
        BuildAvaloniaApp(options).StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp(ManagementIpcClient.ConnectionOptions? options = null)
        => AppBuilder.Configure<App>(() => new App(options ?? new ManagementIpcClient.ConnectionOptions()))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
