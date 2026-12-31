using System.Diagnostics;
using System.Text.Json;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class UpdateCheckResult
{
    public bool UpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string? ReleaseNotes { get; set; }
    public string? InstallerUrl { get; set; }
    public string? ChecksumsUrl { get; set; }
    public string? ReleasePageUrl { get; set; }
}

public sealed class SelfUpdater
{
    public const string CurrentVersion = "1.00.05";
    private const string LatestReleaseApi = "https://api.github.com/repos/popking159/luka-downloader/releases/latest";

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(AppSettings settings, CancellationToken ct = default)
    {
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(20));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"LukaDownloader/{CurrentVersion}");

        var json = await client.GetStringAsync(LatestReleaseApi, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tn) ? tn.GetString() ?? "0.0.0" : "0.0.0";
        var latestClean = tag.TrimStart('v', 'V');
        var htmlUrl = root.TryGetProperty("html_url", out var hu) ? hu.GetString() : null;
        var notes = root.TryGetProperty("body", out var bd) ? bd.GetString() : null;

        string? installerUrl = null;
        string? checksumsUrl = null;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString();
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    installerUrl = url;
                else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    checksumsUrl = url;
            }
        }

        var available = CompareVersions(latestClean, CurrentVersion) > 0;
        return new UpdateCheckResult
        {
            UpdateAvailable = available,
            CurrentVersion = CurrentVersion,
            LatestVersion = latestClean,
            ReleaseNotes = notes,
            InstallerUrl = installerUrl,
            ChecksumsUrl = checksumsUrl,
            ReleasePageUrl = htmlUrl
        };
    }

    public async Task DownloadAndLaunchInstallerAsync(UpdateCheckResult update, AppSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
            throw new InvalidOperationException("Release does not contain a Windows setup installer.");

        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(10));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"LukaDownloader/{CurrentVersion}");

        var tempDir = Path.Combine(Path.GetTempPath(), "LukaDownloaderUpdate");
        Directory.CreateDirectory(tempDir);
        var installerFileName = Path.GetFileName(new Uri(update.InstallerUrl).AbsolutePath);
        var installerPath = Path.Combine(tempDir, installerFileName);

        await using (var remote = await client.GetStreamAsync(update.InstallerUrl, ct).ConfigureAwait(false))
        await using (var local = File.Create(installerPath))
        {
            await remote.CopyToAsync(local, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(update.ChecksumsUrl))
        {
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
                    try { File.Delete(installerPath); } catch { /* ignore */ }
                    throw new InvalidDataException("Downloaded update failed SHA-256 verification.");
                }
            }
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
            UseShellExecute = true
        });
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
