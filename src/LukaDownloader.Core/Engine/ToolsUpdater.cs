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
    public long FfmpegSizeBytes { get; set; }
    public bool DenoInstalled { get; set; }
    public string DenoPath { get; set; } = string.Empty;
}

public sealed class ToolsUpdater
{
    private const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string DenoReleaseUrl = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip";
    private const string FfmpegReleaseApi = "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest";
    private const long MinValidFfmpegBytes = 5L * 1024 * 1024; // Static ffmpeg.exe is ~100+ MB; broken shared stubs are < 1 MB

    private readonly string _toolsDir;
    private readonly SemaphoreSlim _ytDlpLock = new(1, 1);
    private readonly SemaphoreSlim _denoLock = new(1, 1);
    private readonly SemaphoreSlim _ffmpegLock = new(1, 1);

    public ToolsUpdater(string toolsDirectory)
    {
        _toolsDir = toolsDirectory;
        Directory.CreateDirectory(_toolsDir);
    }

    public string ToolsDirectory => _toolsDir;
    public string YtDlpPath => Path.Combine(_toolsDir, "yt-dlp.exe");
    public string FfmpegPath => Path.Combine(_toolsDir, "ffmpeg.exe");
    public string FfprobePath => Path.Combine(_toolsDir, "ffprobe.exe");
    public string DenoPath => Path.Combine(_toolsDir, "deno.exe");

    public bool IsFfmpegValid()
    {
        if (!File.Exists(FfmpegPath)) return false;
        try { return new FileInfo(FfmpegPath).Length >= MinValidFfmpegBytes; }
        catch { return false; }
    }

    public ToolsStatus GetStatus()
    {
        long ffSize = 0;
        if (File.Exists(FfmpegPath))
        {
            try { ffSize = new FileInfo(FfmpegPath).Length; } catch { /* ignore */ }
        }
        return new ToolsStatus
        {
            YtDlpInstalled = File.Exists(YtDlpPath),
            YtDlpPath = YtDlpPath,
            FfmpegInstalled = ffSize >= MinValidFfmpegBytes,
            FfmpegPath = FfmpegPath,
            FfmpegSizeBytes = ffSize,
            DenoInstalled = File.Exists(DenoPath),
            DenoPath = DenoPath
        };
    }

    public async Task<string> EnsureYtDlpAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        await _ytDlpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(YtDlpPath)) return YtDlpPath;
            await UpdateYtDlpCoreAsync(settings, status, ct).ConfigureAwait(false);
            return YtDlpPath;
        }
        finally
        {
            _ytDlpLock.Release();
        }
    }

    public async Task<string> EnsureDenoAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        await _denoLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(DenoPath)) return DenoPath;
            await UpdateDenoCoreAsync(settings, status, ct).ConfigureAwait(false);
            return DenoPath;
        }
        finally
        {
            _denoLock.Release();
        }
    }

    public async Task<string> EnsureFfmpegAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        await _ffmpegLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsFfmpegValid()) return FfmpegPath;
            await UpdateFfmpegCoreAsync(settings, status, ct).ConfigureAwait(false);
            return FfmpegPath;
        }
        finally
        {
            _ffmpegLock.Release();
        }
    }

    public async Task UpdateYtDlpAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        await _ytDlpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await UpdateYtDlpCoreAsync(settings, status, ct).ConfigureAwait(false);
        }
        finally
        {
            _ytDlpLock.Release();
        }
    }

    public async Task UpdateDenoAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        await _denoLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await UpdateDenoCoreAsync(settings, status, ct).ConfigureAwait(false);
        }
        finally
        {
            _denoLock.Release();
        }
    }

    public async Task UpdateFfmpegAsync(
        AppSettings settings,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        await _ffmpegLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await UpdateFfmpegCoreAsync(settings, status, ct).ConfigureAwait(false);
        }
        finally
        {
            _ffmpegLock.Release();
        }
    }

    private async Task UpdateYtDlpCoreAsync(AppSettings settings, IProgress<string>? status, CancellationToken ct)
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

    private async Task UpdateDenoCoreAsync(AppSettings settings, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Downloading latest Deno JavaScript runtime...");
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LukaDownloader/1.0");

        var zipPath = Path.Combine(_toolsDir, "deno-download.zip");
        await using (var respStream = await client.GetStreamAsync(DenoReleaseUrl, ct).ConfigureAwait(false))
        await using (var fs = File.Create(zipPath))
        {
            await respStream.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        status?.Report("Extracting deno.exe...");
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var entry = archive.Entries.FirstOrDefault(e =>
                e.Name.Equals("deno.exe", StringComparison.OrdinalIgnoreCase));

            if (entry is null)
                throw new FileNotFoundException("deno.exe was not found inside the downloaded archive.");

            var tmpExe = DenoPath + ".tmp";
            entry.ExtractToFile(tmpExe, overwrite: true);
            File.Move(tmpExe, DenoPath, overwrite: true);
        }

        try { File.Delete(zipPath); } catch { /* ignore */ }
        status?.Report("deno.exe updated successfully.");
    }

    private async Task UpdateFfmpegCoreAsync(AppSettings settings, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Checking latest static FFmpeg release...");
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
                // Strictly pick STATIC build (never win64-gpl-shared.zip which breaks without DLLs)
                if (name.Contains("win64-gpl", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("shared", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    downloadUrl = asset.GetProperty("browser_download_url").GetString();
                    // Prefer the exact canonical master-latest-win64-gpl.zip when available
                    if (name.Equals("ffmpeg-master-latest-win64-gpl.zip", StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
            throw new InvalidOperationException("Could not find static Windows x64 FFmpeg zip asset in latest release.");

        status?.Report("Downloading static FFmpeg archive...");
        var zipPath = Path.Combine(_toolsDir, "ffmpeg-download.zip");
        await using (var respStream = await client.GetStreamAsync(downloadUrl, ct).ConfigureAwait(false))
        await using (var fs = File.Create(zipPath))
        {
            await respStream.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        status?.Report("Extracting ffmpeg.exe and ffprobe.exe...");
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var ffmpegEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));

            if (ffmpegEntry is null)
                throw new FileNotFoundException("ffmpeg.exe was not found inside the downloaded archive.");

            var tmpFfmpeg = FfmpegPath + ".tmp";
            ffmpegEntry.ExtractToFile(tmpFfmpeg, overwrite: true);
            File.Move(tmpFfmpeg, FfmpegPath, overwrite: true);

            var ffprobeEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("/bin/ffprobe.exe", StringComparison.OrdinalIgnoreCase) ||
                e.Name.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase));
            if (ffprobeEntry is not null)
            {
                var tmpProbe = FfprobePath + ".tmp";
                ffprobeEntry.ExtractToFile(tmpProbe, overwrite: true);
                File.Move(tmpProbe, FfprobePath, overwrite: true);
            }
        }

        try { File.Delete(zipPath); } catch { /* ignore */ }
        status?.Report("Static ffmpeg.exe and ffprobe.exe updated successfully.");
    }
}
