using System.Windows;
using Microsoft.Win32;

namespace LukaDownloader.App.Services;

public sealed record ThemeOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public static class ThemeService
{
    public const string DefaultThemeId = "MidnightNeon";

    public static IReadOnlyList<ThemeOption> AvailableThemes { get; } =
    [
        new("MidnightNeon", "Midnight Neon"),
        new("ObsidianGold", "Obsidian Gold"),
        new("EmeraldCyber", "Emerald Cyber"),
        new("ArcticGlass", "Arctic Glass")
    ];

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
        var id = NormalizeThemeId(themeName);
        var uriPath = $"Themes/{id}.xaml";
        var paletteDict = new ResourceDictionary { Source = new Uri(uriPath, UriKind.Relative) };

        var app = System.Windows.Application.Current;
        if (app is null) return;

        var merged = app.Resources.MergedDictionaries;
        // Replace palette dictionary while preserving BaseControls.xaml
        var existingPalette = merged.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.Contains("MidnightNeon.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("ObsidianGold.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("EmeraldCyber.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("ArcticGlass.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)));

        if (existingPalette is not null)
        {
            var idx = merged.IndexOf(existingPalette);
            merged[idx] = paletteDict;
        }
        else
        {
            merged.Insert(0, paletteDict);
        }

        // Ensure BaseControls.xaml is always loaded right after palette
        var hasControls = merged.Any(d =>
            d.Source is not null && d.Source.OriginalString.Contains("BaseControls.xaml", StringComparison.OrdinalIgnoreCase));
        if (!hasControls)
        {
            merged.Add(new ResourceDictionary { Source = new Uri("Themes/BaseControls.xaml", UriKind.Relative) });
        }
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
