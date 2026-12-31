using System.Windows;
using Microsoft.Win32;

namespace LukaDownloader.App.Services;

public static class ThemeService
{
    public static void Apply(string themeName)
    {
        var resolved = themeName;
        if (string.Equals(themeName, "System", StringComparison.OrdinalIgnoreCase))
        {
            resolved = IsWindowsDarkMode() ? "Dark" : "Light";
        }

        var uriPath = string.Equals(resolved, "Light", StringComparison.OrdinalIgnoreCase)
            ? "Themes/LightTheme.xaml"
            : "Themes/DarkTheme.xaml";

        var dict = new ResourceDictionary { Source = new Uri(uriPath, UriKind.Relative) };
        var app = System.Windows.Application.Current;
        if (app is null) return;

        var existing = app.Resources.MergedDictionaries
            .FirstOrDefault(d => d.Source is not null && d.Source.OriginalString.Contains("Theme.xaml", StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
            app.Resources.MergedDictionaries.Remove(existing);

        app.Resources.MergedDictionaries.Add(dict);
    }

    private static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i ? i == 0 : true;
        }
        catch
        {
            return true;
        }
    }
}
