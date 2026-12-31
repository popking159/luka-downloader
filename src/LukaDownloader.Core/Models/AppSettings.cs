using System.Security.Cryptography;

namespace LukaDownloader.Core.Models;

public enum ProxyType
{
    Http,
    Socks5
}

public class AppSettings
{
    public string DefaultDownloadFolder { get; set; } = GetDefaultDownloadsFolder();
    public int MaxConnectionsPerDownload { get; set; } = 8;
    public int MaxConcurrentDownloads { get; set; } = 3;
    public int MaxRetries { get; set; } = 5;
    public int TimeoutSeconds { get; set; } = 30;
    public long GlobalSpeedLimitBytes { get; set; } = 512 * 1024;
    public bool GlobalSpeedLimitEnabled { get; set; }

    public string Language { get; set; } = "en";
    public string Theme { get; set; } = "MidnightNeon";

    public bool MonitorClipboard { get; set; } = true;
    public List<string> ClipboardExtensions { get; set; } =
    [
        ".zip", ".rar", ".7z", ".tar", ".gz", ".iso",
        ".exe", ".msi", ".apk", ".dmg",
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m3u8",
        ".mp3", ".m4a", ".flac", ".wav", ".ogg",
        ".pdf", ".docx", ".xlsx", ".pptx", ".epub",
        ".torrent"
    ];

    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool PlaySoundOnComplete { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;

    public int BridgePort { get; set; } = 9654;
    public string BridgeToken { get; set; } = GenerateBridgeToken();

    public bool ProxyEnabled { get; set; }
    public ProxyType ProxyType { get; set; } = ProxyType.Http;
    public string ProxyHost { get; set; } = string.Empty;
    public int ProxyPort { get; set; } = 8080;
    public string? ProxyUsername { get; set; }
    public string? ProxyPassword { get; set; }

    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoUpdateTools { get; set; } = true;
    public DateTimeOffset? LastToolsUpdateCheck { get; set; }
    public PostDownloadAction PostDownloadAction { get; set; } = PostDownloadAction.None;

    public List<CategoryRule> Categories { get; set; } = CategoryRule.CreateDefaults(GetDefaultDownloadsFolder());
    public List<QueueConfig> Queues { get; set; } =
    [
        new QueueConfig { Name = "Main Queue", MaxConcurrentDownloads = 3, IsRunning = true },
        new QueueConfig { Name = "Night Queue", MaxConcurrentDownloads = 2, IsRunning = false, ScheduleEnabled = true, StartTimeEnabled = true, StartTime = new(2, 0, 0), StopTimeEnabled = true, StopTime = new(7, 0, 0) }
    ];

    public List<string> GetAllCapturedExtensions()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var ext in ClipboardExtensions.Concat(Categories.SelectMany(c => c.Extensions)))
        {
            var normalized = ext.Trim().ToLowerInvariant();
            if (normalized.Length == 0) continue;
            if (!normalized.StartsWith('.')) normalized = "." + normalized;
            if (seen.Add(normalized)) list.Add(normalized);
        }
        return list;
    }

    public static string GetDefaultDownloadsFolder()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(userProfile, "Downloads");
        return Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    public static string GenerateBridgeToken()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }
}
