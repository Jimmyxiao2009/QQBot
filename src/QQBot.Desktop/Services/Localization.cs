using System.Globalization;
using System.Text.Json;
using System.Reflection;

namespace QQBot.Desktop.Services;

public static class Localization
{
    private static readonly IReadOnlyDictionary<string, string> Chinese = Load("zh-CN");
    private static readonly IReadOnlyDictionary<string, string> English = Load("en");
    public static event EventHandler? CurrentCultureChanged;

    public static string CurrentLanguage { get; private set; } = "zh-CN";

    public static void ApplyLanguage(string language)
    {
        CurrentLanguage = language == "en" ? "en" : "zh-CN";
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(CurrentLanguage);
        CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
        if (Avalonia.Application.Current is { } app)
        {
            foreach (var pair in (CurrentLanguage == "en" ? English : Chinese))
                app.Resources[pair.Key] = pair.Value;
        }
        CurrentCultureChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key, params object[] args)
    {
        var strings = CurrentLanguage == "en" ? English : Chinese;
        var format = strings.GetValueOrDefault(key) ?? Chinese.GetValueOrDefault(key) ?? key;
        return args.Length == 0 ? format : string.Format(CultureInfo.CurrentCulture, format, args);
    }

    private static IReadOnlyDictionary<string, string> Load(string language)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream($"QQBot.Desktop.Assets.Strings.{language}.json")
            ?? throw new InvalidOperationException($"Missing localization resource: {language}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Invalid localization resource: {language}");
    }
}
