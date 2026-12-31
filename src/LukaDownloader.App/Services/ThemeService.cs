using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace LukaDownloader.App.Services;

public sealed record ThemeOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public static class ThemeService
{
    public const string DefaultThemeId = "MidnightNeon";
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static string _currentThemeId = DefaultThemeId;
    private static bool _hookRegistered;

    public static IReadOnlyList<ThemeOption> AvailableThemes { get; } =
    [
        new("MidnightNeon", "Midnight Neon"),
        new("ObsidianGold", "Obsidian Gold"),
        new("EmeraldCyber", "Emerald Cyber"),
        new("ArcticGlass", "Arctic Glass")
    ];

    public static bool IsDarkTheme(string? themeName)
        => !NormalizeThemeId(themeName).Equals("ArcticGlass", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeThemeId(string? themeName)
    {
        if (string.IsNullOrWhiteSpace(themeName))
            return DefaultThemeId;

        return themeName.Trim().ToLowerInvariant() switch
        {
            "midnightneon" or "dark" or "midnight neon" => "MidnightNeon",
            "obsidiangold" or "obsidian gold" or "gold" => "ObsidianGold",
            "emeraldcyber" or "emerald cyber" or "emerald" => "EmeraldCyber",
            "arcticglass" or "light" or "arctic glass" => "ArcticGlass",
            "system" => IsWindowsDarkMode() ? "MidnightNeon" : "ArcticGlass",
            _ => DefaultThemeId
        };
    }

    public static void Apply(string? themeName)
    {
        EnsureWindowChromeHook();

        var id = NormalizeThemeId(themeName);
        _currentThemeId = id;
        var uriPath = $"Themes/{id}.xaml";
        var paletteDict = new ResourceDictionary { Source = new Uri(uriPath, UriKind.Relative) };

        var app = System.Windows.Application.Current;
        if (app is null) return;

        var merged = app.Resources.MergedDictionaries;
        var existingPalette = merged.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.Contains("MidnightNeon.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("ObsidianGold.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("EmeraldCyber.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("ArcticGlass.xaml", StringComparison.OrdinalIgnoreCase)));

        if (existingPalette is not null)
        {
            var idx = merged.IndexOf(existingPalette);
            merged[idx] = paletteDict;
        }
        else
        {
            merged.Insert(0, paletteDict);
        }

        var hasControls = merged.Any(d =>
            d.Source is not null && d.Source.OriginalString.Contains("BaseControls.xaml", StringComparison.OrdinalIgnoreCase));
        if (!hasControls)
        {
            merged.Add(new ResourceDictionary { Source = new Uri("Themes/BaseControls.xaml", UriKind.Relative) });
        }

        // Apply matching dark/light native titlebar chrome to all open windows
        foreach (Window win in app.Windows)
        {
            ApplyWindowChrome(win);
        }
    }

    public static void ApplyWindowChrome(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var useDark = IsDarkTheme(_currentThemeId) ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions without DWM dark titlebar support
        }
    }

    private static void EnsureWindowChromeHook()
    {
        if (_hookRegistered) return;
        _hookRegistered = true;
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window win)
                    ApplyWindowChrome(win);
            }));
    }

    public static string CycleNext(string? currentThemeId)
    {
        var norm = NormalizeThemeId(currentThemeId);
        var idx = 0;
        for (var i = 0; i < AvailableThemes.Count; i++)
        {
            if (AvailableThemes[i].Id.Equals(norm, StringComparison.OrdinalIgnoreCase))
            {
                idx = (i + 1) % AvailableThemes.Count;
                break;
            }
        }
        return AvailableThemes[idx].Id;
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
