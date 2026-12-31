using System.IO.Compression;
using System.Text.Json;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class ToolsStatus
{
    public bool YtDlpInstalled { get; set; }
    public string YtDlpPath { get; set; } = string.Empty;
    public bool FfmpegInstalled { get; set; }
    public string FfmpegPath { get; set; } = string.Empty;
}

public sealed class ToolsUpdater
{
    private const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string FfmpegReleaseApi = "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest";

    private readonly string _toolsDir;

    public ToolsUpdater(string toolsDirectory)
    {
        _toolsDir = toolsDirectory;
        Directory.CreateDirectory(_toolsDir);
    }

    public string ToolsDirectory => _toolsDir;
    public string YtDlpPath => Path.Combine(_toolsDir, "yt-dlp.exe");
    public string FfmpegPath => Path.Combine(_toolsDir, "ffmpeg.exe");

    public ToolsStatus GetStatus() => new()
    {
        YtDlpInstalled = File.Exists(YtDlpPath),
        YtDlpPath = YtDlpPath,
        FfmpegInstalled = File.Exists(FfmpegPath),
        FfmpegPath = FfmpegPath
    };

    public async Task<string> EnsureYtDlpAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        if (File.Exists(YtDlpPath)) return YtDlpPath;
        await UpdateYtDlpAsync(settings, status, ct).ConfigureAwait(false);
        return YtDlpPath;
    }

    public async Task UpdateYtDlpAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        status?.Report("Downloading latest yt-dlp.exe...");
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LukaDownloader/1.0");

        var tmpPath = YtDlpPath + ".tmp";
        await using (var respStream = await client.GetStreamAsync(YtDlpReleaseUrl, ct).ConfigureAwait(false))
        await using (var fs = File.Create(tmpPath))
        {
            await respStream.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        File.Move(tmpPath, YtDlpPath, overwrite: true);
        status?.Report("yt-dlp.exe updated successfully.");
    }

    public async Task UpdateFfmpegAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        status?.Report("Checking latest FFmpeg release...");
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(10));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LukaDownloader/1.0");

        var json = await client.GetStringAsync(FfmpegReleaseApi, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        string? downloadUrl = null;
        if (doc.RootElement.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (name.Contains("win64-gpl", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    downloadUrl = asset.GetProperty("browser_download_url").GetString();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
            throw new InvalidOperationException("Could not find Windows x64 FFmpeg zip asset in latest release.");

        status?.Report("Downloading FFmpeg archive...");
        var zipPath = Path.Combine(_toolsDir, "ffmpeg-download.zip");
        await using (var respStream = await client.GetStreamAsync(downloadUrl, ct).ConfigureAwait(false))
        await using (var fs = File.Create(zipPath))
        {
            await respStream.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        status?.Report("Extracting ffmpeg.exe...");
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var entry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));

            if (entry is null)
                throw new FileNotFoundException("ffmpeg.exe was not found inside the downloaded archive.");

            var tmpExe = FfmpegPath + ".tmp";
            entry.ExtractToFile(tmpExe, overwrite: true);
            File.Move(tmpExe, FfmpegPath, overwrite: true);
        }

        try { File.Delete(zipPath); } catch { /* ignore */ }
        status?.Report("ffmpeg.exe updated successfully.");
    }
}
