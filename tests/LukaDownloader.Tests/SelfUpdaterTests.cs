using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Tests;

public sealed class SelfUpdaterTests : IDisposable
{
    private readonly List<string> _filesToDelete = [];

    [Fact]
    public async Task CheckForUpdatesAsync_NewerRelease_ParsesVersionAssetsAndNotes()
    {
        using var server = new MockHttpServer((_, path, _) =>
        {
            if (path == "/releases/latest")
            {
                var payload = JsonSerializer.Serialize(new
                {
                    tag_name = "v9.99.99",
                    html_url = "https://github.com/popking159/luka-downloader/releases/tag/v9.99.99",
                    body = "Brand new release notes",
                    published_at = "2026-12-31T20:00:00Z",
                    assets = new object[]
                    {
                        new { name = "LukaDownloader-Setup-9.99.99.exe", browser_download_url = "https://example.com/LukaDownloader-Setup-9.99.99.exe", size = 54321000L },
                        new { name = "SHA256SUMS.txt", browser_download_url = "https://example.com/SHA256SUMS.txt", size = 256L }
                    }
                });
                return new MockHttpResponse { ContentType = "application/json", Body = Encoding.UTF8.GetBytes(payload) };
            }
            return new MockHttpResponse { StatusCode = 404, Reason = "Not Found" };
        });

        var updater = new SelfUpdater($"{server.BaseUrl}/releases/latest");
        var res = await updater.CheckForUpdatesAsync(new AppSettings());

        Assert.True(res.UpdateAvailable);
        Assert.Equal(SelfUpdater.CurrentVersion, res.CurrentVersion);
        Assert.Equal("9.99.99", res.LatestVersion);
        Assert.Equal("LukaDownloader-Setup-9.99.99.exe", res.InstallerFileName);
        Assert.Equal(54321000L, res.InstallerSizeBytes);
        Assert.Equal("https://example.com/LukaDownloader-Setup-9.99.99.exe", res.InstallerUrl);
        Assert.Equal("https://example.com/SHA256SUMS.txt", res.ChecksumsUrl);
        Assert.Equal("Brand new release notes", res.ReleaseNotes);
        Assert.NotNull(res.PublishedAt);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_SameVersion_ReturnsUpToDate()
    {
        using var server = new MockHttpServer((_, _, _) =>
        {
            var payload = JsonSerializer.Serialize(new
            {
                tag_name = $"v{SelfUpdater.CurrentVersion}",
                html_url = $"https://github.com/popking159/luka-downloader/releases/tag/v{SelfUpdater.CurrentVersion}",
                body = "Current release",
                assets = Array.Empty<object>()
            });
            return new MockHttpResponse { ContentType = "application/json", Body = Encoding.UTF8.GetBytes(payload) };
        });

        var updater = new SelfUpdater($"{server.BaseUrl}/releases/latest");
        var res = await updater.CheckForUpdatesAsync(new AppSettings());

        Assert.False(res.UpdateAvailable);
        Assert.Equal(SelfUpdater.CurrentVersion, res.LatestVersion);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_NotFound_ReturnsNoUpdateGracefully()
    {
        using var server = new MockHttpServer((_, _, _) =>
            new MockHttpResponse { StatusCode = 404, Reason = "Not Found", Body = Encoding.UTF8.GetBytes("{\"message\":\"Not Found\"}") });

        var updater = new SelfUpdater($"{server.BaseUrl}/releases/latest");
        var res = await updater.CheckForUpdatesAsync(new AppSettings());

        Assert.False(res.UpdateAvailable);
        Assert.Equal(SelfUpdater.CurrentVersion, res.LatestVersion);
        Assert.Contains("No published releases", res.ReleaseNotes);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_ValidChecksum_ReportsProgressAndSucceeds()
    {
        var fakeBytes = new byte[128 * 1024];
        new Random(7).NextBytes(fakeBytes);
        var sha = Convert.ToHexString(SHA256.HashData(fakeBytes)).ToLowerInvariant();
        var fileName = $"LukaDownloader-TestSetup-{Guid.NewGuid():N}.exe";

        using var server = new MockHttpServer((_, path, _) =>
        {
            if (path == $"/{fileName}")
                return new MockHttpResponse { ContentType = "application/octet-stream", Body = fakeBytes };
            if (path == "/SHA256SUMS.txt")
                return new MockHttpResponse { ContentType = "text/plain", Body = Encoding.UTF8.GetBytes($"{sha}  {fileName}\n") };
            return new MockHttpResponse { StatusCode = 404, Reason = "Not Found" };
        });

        var update = new UpdateCheckResult
        {
            UpdateAvailable = true,
            LatestVersion = "9.99.99",
            InstallerFileName = fileName,
            InstallerSizeBytes = fakeBytes.Length,
            InstallerUrl = $"{server.BaseUrl}/{fileName}",
            ChecksumsUrl = $"{server.BaseUrl}/SHA256SUMS.txt"
        };

        var reported = new List<UpdateDownloadProgress>();
        var progress = new SyncProgress<UpdateDownloadProgress>(p => reported.Add(p));

        var updater = new SelfUpdater();
        var downloadedPath = await updater.DownloadAndVerifyInstallerAsync(update, new AppSettings(), progress);
        _filesToDelete.Add(downloadedPath);

        Assert.True(File.Exists(downloadedPath));
        Assert.Equal(fakeBytes, await File.ReadAllBytesAsync(downloadedPath));
        Assert.Contains(reported, p => p.Stage == "Downloading" && p.BytesReceived == fakeBytes.Length);
        Assert.Contains(reported, p => p.Stage.Contains("Verifying", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(reported, p => p.Stage == "Ready to install");
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_CorruptChecksum_ThrowsAndDeletesFile()
    {
        var fakeBytes = new byte[64 * 1024];
        new Random(9).NextBytes(fakeBytes);
        var fileName = $"LukaDownloader-BadSetup-{Guid.NewGuid():N}.exe";
        var expectedPath = Path.Combine(Path.GetTempPath(), "LukaDownloaderUpdate", fileName);
        _filesToDelete.Add(expectedPath);

        using var server = new MockHttpServer((_, path, _) =>
        {
            if (path == $"/{fileName}")
                return new MockHttpResponse { ContentType = "application/octet-stream", Body = fakeBytes };
            if (path == "/SHA256SUMS.txt")
                return new MockHttpResponse
                {
                    ContentType = "text/plain",
                    Body = Encoding.UTF8.GetBytes($"{new string('0', 64)}  {fileName}\n")
                };
            return new MockHttpResponse { StatusCode = 404, Reason = "Not Found" };
        });

        var update = new UpdateCheckResult
        {
            UpdateAvailable = true,
            LatestVersion = "9.99.99",
            InstallerFileName = fileName,
            InstallerSizeBytes = fakeBytes.Length,
            InstallerUrl = $"{server.BaseUrl}/{fileName}",
            ChecksumsUrl = $"{server.BaseUrl}/SHA256SUMS.txt"
        };

        var updater = new SelfUpdater();
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAndVerifyInstallerAsync(update, new AppSettings()));
        Assert.False(File.Exists(expectedPath));
    }

    private sealed class SyncProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    public void Dispose()
    {
        foreach (var path in _filesToDelete)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
        }
    }
}
