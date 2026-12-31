using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace LukaDownloader.App.Services;

public sealed record DetectedBrowser(string Name, string ExecutablePath, string ExtensionsUrl, bool IsFirefox);

public static class BrowserExtensionService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string? FindExtensionDirectory()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "extension"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LukaDownloader", "extension"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "extension"))
        };

        return candidates.FirstOrDefault(dir =>
            Directory.Exists(dir) && File.Exists(Path.Combine(dir, "manifest.json")));
    }

    public static string? GetFirefoxExtensionDirectory(string? chromiumExtDir = null)
    {
        var extDir = chromiumExtDir ?? FindExtensionDirectory();
        if (string.IsNullOrWhiteSpace(extDir)) return null;
        var parent = Path.GetDirectoryName(extDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(parent) ? null : Path.Combine(parent, "extension-firefox");
    }

    /// <summary>
    /// Writes bridge-config.json into the extension directory (and builds a ready-to-load
    /// extension-firefox folder) so browser extensions pair automatically with zero manual pasting.
    /// </summary>
    public static string? SyncBridgeConfig(int port, string token, IEnumerable<string>? interceptExtensions = null)
    {
        var extDir = FindExtensionDirectory();
        if (string.IsNullOrWhiteSpace(extDir)) return null;

        try
        {
            var extList = interceptExtensions?
                .Select(e => e.Trim().ToLowerInvariant())
                .Where(e => e.Length > 0)
                .Select(e => e.StartsWith('.') ? e : "." + e)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            object payload = extList is { Count: > 0 }
                ? new { port, token, interceptExtensions = extList }
                : new { port, token };

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            var cfgPath = Path.Combine(extDir, "bridge-config.json");
            File.WriteAllText(cfgPath, json);

            var ffDir = GetFirefoxExtensionDirectory(extDir);
            if (!string.IsNullOrWhiteSpace(ffDir))
            {
                PrepareFirefoxDirectory(extDir, ffDir, json);
            }

            return extDir;
        }
        catch
        {
            return extDir;
        }
    }

    private static void PrepareFirefoxDirectory(string sourceExtDir, string ffDir, string bridgeConfigJson)
    {
        Directory.CreateDirectory(ffDir);
        foreach (var file in Directory.GetFiles(sourceExtDir))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("manifest.firefox.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("bridge-config.json", StringComparison.OrdinalIgnoreCase))
                continue;

            File.Copy(file, Path.Combine(ffDir, name), overwrite: true);
        }

        var ffManifestSrc = Path.Combine(sourceExtDir, "manifest.firefox.json");
        if (File.Exists(ffManifestSrc))
            File.Copy(ffManifestSrc, Path.Combine(ffDir, "manifest.json"), overwrite: true);

        File.WriteAllText(Path.Combine(ffDir, "bridge-config.json"), bridgeConfigJson);

        var iconsSrc = Path.Combine(sourceExtDir, "icons");
        if (Directory.Exists(iconsSrc))
        {
            var iconsDst = Path.Combine(ffDir, "icons");
            Directory.CreateDirectory(iconsDst);
            foreach (var iconFile in Directory.GetFiles(iconsSrc))
            {
                File.Copy(iconFile, Path.Combine(iconsDst, Path.GetFileName(iconFile)), overwrite: true);
            }
        }
    }

    public static List<DetectedBrowser> DetectInstalledBrowsers()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var defs = new (string Name, string Url, bool IsFirefox, string[] Paths)[]
        {
            ("Google Chrome", "chrome://extensions", false,
                [Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                 Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                 Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe")]),
            ("Microsoft Edge", "edge://extensions", false,
                [Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
                 Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe")]),
            ("Brave", "brave://extensions", false,
                [Path.Combine(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                 Path.Combine(local, "BraveSoftware", "Brave-Browser", "Application", "brave.exe")]),
            ("Opera", "opera://extensions", false,
                [Path.Combine(local, "Programs", "Opera", "opera.exe"),
                 Path.Combine(pf, "Opera", "opera.exe")]),
            ("Opera GX", "opera://extensions", false,
                [Path.Combine(local, "Programs", "Opera GX", "opera.exe")]),
            ("Vivaldi", "vivaldi://extensions", false,
                [Path.Combine(local, "Vivaldi", "Application", "vivaldi.exe"),
                 Path.Combine(pf, "Vivaldi", "Application", "vivaldi.exe")]),
            ("Mozilla Firefox", "about:debugging#/runtime/this-firefox", true,
                [Path.Combine(pf, "Mozilla Firefox", "firefox.exe"),
                 Path.Combine(pf86, "Mozilla Firefox", "firefox.exe")])
        };

        var result = new List<DetectedBrowser>();
        foreach (var d in defs)
        {
            var found = d.Paths.FirstOrDefault(File.Exists);
            if (!string.IsNullOrWhiteSpace(found))
                result.Add(new DetectedBrowser(d.Name, found, d.Url, d.IsFirefox));
        }
        return result;
    }

    public static string LaunchBrowserExtensionSetup(DetectedBrowser browser, int port, string token, IEnumerable<string>? interceptExtensions = null)
    {
        var extDir = SyncBridgeConfig(port, token, interceptExtensions)
            ?? throw new DirectoryNotFoundException("Could not locate the Luka Downloader extension folder.");

        var pathToCopy = browser.IsFirefox
            ? Path.Combine(GetFirefoxExtensionDirectory(extDir) ?? extDir, "manifest.json")
            : extDir;

        System.Windows.Clipboard.SetText(pathToCopy);

        Process.Start(new ProcessStartInfo
        {
            FileName = browser.ExecutablePath,
            Arguments = browser.ExtensionsUrl,
            UseShellExecute = true
        });

        return pathToCopy;
    }
}
