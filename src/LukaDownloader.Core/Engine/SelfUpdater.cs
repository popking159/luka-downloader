using System.Diagnostics;
using System.Net;
using System.Text.Json;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed record UpdateDownloadProgress(long BytesReceived, long TotalBytes, string Stage)
{
    public double Percent => TotalBytes > 0 ? Math.Clamp((double)BytesReceived / TotalBytes * 100.0, 0.0, 100.0) : 0.0;
}

public sealed class UpdateCheckResult
{
    public bool UpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string? ReleaseNotes { get; set; }
    public string? InstallerUrl { get; set; }
    public string? InstallerFileName { get; set; }
    public long InstallerSizeBytes { get; set; }
    public string? ChecksumsUrl { get; set; }
    public string? ReleasePageUrl { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}

public sealed class SelfUpdater
{
    public const string CurrentVersion = "1.00.08";
    private const string DefaultLatestReleaseApi = "https://api.github.com/repos/popking159/luka-downloader/releases/latest";
    private readonly string _latestReleaseApi;

    public SelfUpdater(string? latestReleaseApiUrl = null)
    {
        _latestReleaseApi = string.IsNullOrWhiteSpace(latestReleaseApiUrl)
            ? DefaultLatestReleaseApi
            : latestReleaseApiUrl;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(AppSettings settings, CancellationToken ct = default)
    {
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(20));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"LukaDownloader/{CurrentVersion}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

        using var resp = await client.GetAsync(_latestReleaseApi, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult
            {
                UpdateAvailable = false,
                CurrentVersion = CurrentVersion,
                LatestVersion = CurrentVersion,
                ReleaseNotes = "No published releases found on GitHub yet.",
                ReleasePageUrl = "https://github.com/popking159/luka-downloader/releases"
            };
        }

        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tn) ? tn.GetString() ?? "0.0.0" : "0.0.0";
        var latestClean = tag.TrimStart('v', 'V');
        var htmlUrl = root.TryGetProperty("html_url", out var hu) ? hu.GetString() : null;
        var notes = root.TryGetProperty("body", out var bd) ? bd.GetString() : null;
        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pa) &&
            DateTimeOffset.TryParse(pa.GetString(), out var parsedDate))
        {
            publishedAt = parsedDate;
        }

        string? installerUrl = null;
        string? installerFileName = null;
        long installerSize = 0;
        string? fallbackExeUrl = null;
        string? fallbackExeName = null;
        long fallbackExeSize = 0;
        string? checksumsUrl = null;

        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0L;

                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        installerUrl = url;
                        installerFileName = name;
                        installerSize = size;
                    }
                    else if (fallbackExeUrl is null)
                    {
                        fallbackExeUrl = url;
                        fallbackExeName = name;
                        fallbackExeSize = size;
                    }
                }
                else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = url;
                }
            }
        }

        if (installerUrl is null && fallbackExeUrl is not null)
        {
            installerUrl = fallbackExeUrl;
            installerFileName = fallbackExeName;
            installerSize = fallbackExeSize;
        }

        var available = CompareVersions(latestClean, CurrentVersion) > 0;
        return new UpdateCheckResult
        {
            UpdateAvailable = available,
            CurrentVersion = CurrentVersion,
            LatestVersion = latestClean,
            ReleaseNotes = notes,
            InstallerUrl = installerUrl,
            InstallerFileName = installerFileName,
            InstallerSizeBytes = installerSize,
            ChecksumsUrl = checksumsUrl,
            ReleasePageUrl = htmlUrl,
            PublishedAt = publishedAt
        };
    }

    public async Task<string> DownloadAndVerifyInstallerAsync(
        UpdateCheckResult update,
        AppSettings settings,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
            throw new InvalidOperationException("Release does not contain a Windows setup installer.");

        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(10));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"LukaDownloader/{CurrentVersion}");

        var tempDir = Path.Combine(Path.GetTempPath(), "LukaDownloaderUpdate");
        Directory.CreateDirectory(tempDir);
        var installerFileName = !string.IsNullOrWhiteSpace(update.InstallerFileName)
            ? Path.GetFileName(update.InstallerFileName)
            : Path.GetFileName(new Uri(update.InstallerUrl).AbsolutePath);
        if (string.IsNullOrWhiteSpace(installerFileName))
            installerFileName = $"LukaDownloader-Setup-{update.LatestVersion}.exe";
        var installerPath = Path.Combine(tempDir, installerFileName);

        long totalBytes = update.InstallerSizeBytes;
        long receivedBytes = 0;

        try
        {
            using var resp = await client.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength is > 0)
                totalBytes = resp.Content.Headers.ContentLength.Value;

            progress?.Report(new UpdateDownloadProgress(0, totalBytes, "Downloading"));

            var buffer = new byte[81920];
            var lastReport = DateTimeOffset.UtcNow;

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var local = File.Create(installerPath))
            {
                int read;
                while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    receivedBytes += read;

                    var now = DateTimeOffset.UtcNow;
                    if ((now - lastReport).TotalMilliseconds >= 100)
                    {
                        progress?.Report(new UpdateDownloadProgress(receivedBytes, totalBytes, "Downloading"));
                        lastReport = now;
                    }
                }
            }

            progress?.Report(new UpdateDownloadProgress(receivedBytes, Math.Max(totalBytes, receivedBytes), "Downloading"));

            if (!string.IsNullOrWhiteSpace(update.ChecksumsUrl))
            {
                progress?.Report(new UpdateDownloadProgress(receivedBytes, Math.Max(totalBytes, receivedBytes), "Verifying SHA-256 checksum..."));
                var sumsText = await client.GetStringAsync(update.ChecksumsUrl, ct).ConfigureAwait(false);
                var expected = sumsText
                    .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                    .FirstOrDefault(parts => parts.Length >= 2 && parts[^1].EndsWith(installerFileName, StringComparison.OrdinalIgnoreCase))
                    ?[0];

                if (!string.IsNullOrWhiteSpace(expected))
                {
                    var verify = await ChecksumService.VerifyAsync(installerPath, "SHA256", expected, ct: ct).ConfigureAwait(false);
                    if (verify.IsMatch == false)
                    {
                        TryDeleteFile(installerPath);
                        throw new InvalidDataException("Downloaded update failed SHA-256 verification.");
                    }
                }
            }

            progress?.Report(new UpdateDownloadProgress(receivedBytes, Math.Max(totalBytes, receivedBytes), "Ready to install"));
            return installerPath;
        }
        catch
        {
            TryDeleteFile(installerPath);
            throw;
        }
    }

    public static void LaunchInstaller(string installerPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/SILENT /SP- /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /NORESTART",
            UseShellExecute = true
        });
    }

    public async Task DownloadAndLaunchInstallerAsync(
        UpdateCheckResult update,
        AppSettings settings,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var installerPath = await DownloadAndVerifyInstallerAsync(update, settings, progress, ct).ConfigureAwait(false);
        LaunchInstaller(installerPath);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    public static int CompareVersions(string a, string b)
    {
        var pa = ParseParts(a);
        var pb = ParseParts(b);
        if (pa is not null && pb is not null)
        {
            var len = Math.Max(pa.Length, pb.Length);
            for (var i = 0; i < len; i++)
            {
                var va = i < pa.Length ? pa[i] : 0;
                var vb = i < pb.Length ? pb[i] : 0;
                var cmp = va.CompareTo(vb);
                if (cmp != 0) return cmp;
            }
            return 0;
        }
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static int[]? ParseParts(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var clean = version.Trim().TrimStart('v', 'V').Split('-')[0];
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var result = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out var n)) return null;
            result[i] = n;
        }
        return result;
    }
}
