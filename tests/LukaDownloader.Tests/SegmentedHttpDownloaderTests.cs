using System.Diagnostics;
using System.Security.Cryptography;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Tests;

public class SegmentedHttpDownloaderTests
{
    private static byte[] CreateTestPayload(int size)
    {
        var data = new byte[size];
        Random.Shared.NextBytes(data);
        return data;
    }

    private static string Sha256(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    [Fact]
    public async Task EightConnections_ProducesByteIdenticalFile()
    {
        var payload = CreateTestPayload(3 * 1024 * 1024 + 137);
        using var server = new MockHttpServer((method, _, hdrs) =>
            MockHttpServer.ServeRangeAwareFile(method, payload, hdrs, supportRanges: true, "attachment; filename=\"sample.bin\""));

        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_test_{Guid.NewGuid():N}");
        try
        {
            var downloader = new SegmentedHttpDownloader();
            var item = new DownloadItem
            {
                Url = $"{server.BaseUrl}/file",
                SaveDirectory = tempDir,
                ConnectionCount = 8
            };
            await downloader.DownloadAsync(item, new AppSettings { MaxRetries = 3 }, null, null, CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, item.Status);
            Assert.Equal("sample.bin", item.FileName);
            Assert.True(item.Segments.Count >= 4);
            var downloaded = await File.ReadAllBytesAsync(item.FullPath);
            Assert.Equal(Sha256(payload), Sha256(downloaded));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task PauseAndResume_ProducesByteIdenticalFile()
    {
        var payload = CreateTestPayload(2 * 1024 * 1024);
        using var server = new MockHttpServer((method, _, hdrs) =>
            MockHttpServer.ServeRangeAwareFile(method, payload, hdrs, supportRanges: true));

        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_test_{Guid.NewGuid():N}");
        try
        {
            var downloader = new SegmentedHttpDownloader();
            var item = new DownloadItem
            {
                Url = $"{server.BaseUrl}/resume.bin",
                SaveDirectory = tempDir,
                ConnectionCount = 4
            };
            // Slow limit so we can reliably cancel mid-download
            var limiter = new SpeedLimiter(180 * 1024);
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(600);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                downloader.DownloadAsync(item, new AppSettings { MaxRetries = 2 }, limiter, null, cts.Token));

            Assert.True(File.Exists(item.TempPath));
            var partialBytes = item.DownloadedBytes;
            Assert.True(partialBytes > 0 && partialBytes < payload.Length);

            // Resume with unlimited speed
            await downloader.DownloadAsync(item, new AppSettings { MaxRetries = 3 }, null, null, CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, item.Status);
            var finalBytes = await File.ReadAllBytesAsync(item.FullPath);
            Assert.Equal(Sha256(payload), Sha256(finalBytes));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ServerWithoutRanges_FallsBackToSingleStream()
    {
        var payload = CreateTestPayload(512 * 1024 + 55);
        using var server = new MockHttpServer((method, _, hdrs) =>
            MockHttpServer.ServeRangeAwareFile(method, payload, hdrs, supportRanges: false));

        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_test_{Guid.NewGuid():N}");
        try
        {
            var downloader = new SegmentedHttpDownloader();
            var item = new DownloadItem
            {
                Url = $"{server.BaseUrl}/noranges.bin",
                SaveDirectory = tempDir,
                ConnectionCount = 8
            };
            await downloader.DownloadAsync(item, new AppSettings(), null, null, CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, item.Status);
            Assert.False(item.SupportsResume);
            var finalBytes = await File.ReadAllBytesAsync(item.FullPath);
            Assert.Equal(Sha256(payload), Sha256(finalBytes));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task TransientServerDrop_RetriesAndCompletes()
    {
        var payload = CreateTestPayload(1024 * 1024);
        var droppedOnce = 0;
        using var server = new MockHttpServer((method, _, hdrs) =>
        {
            var r = MockHttpServer.ServeRangeAwareFile(method, payload, hdrs, supportRanges: true);
            if (method == "GET" && hdrs.ContainsKey("Range") && Interlocked.Exchange(ref droppedOnce, 1) == 0)
                r.DropEarlyOnce = true;
            return r;
        });

        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_test_{Guid.NewGuid():N}");
        try
        {
            var downloader = new SegmentedHttpDownloader();
            var item = new DownloadItem
            {
                Url = $"{server.BaseUrl}/flaky.bin",
                SaveDirectory = tempDir,
                ConnectionCount = 4
            };
            await downloader.DownloadAsync(item, new AppSettings { MaxRetries = 4 }, null, null, CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, item.Status);
            Assert.Equal(Sha256(payload), Sha256(await File.ReadAllBytesAsync(item.FullPath)));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task SpeedLimiter_BoundsTransferRate()
    {
        var limiter = new SpeedLimiter(256 * 1024); // 256 KB/s
        var sw = Stopwatch.StartNew();
        // Send 384 KB -> should take meaningfully > 0.4s
        for (var i = 0; i < 6; i++)
            await limiter.ThrottleAsync(64 * 1024, CancellationToken.None);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds >= 400, $"Expected throttle delay >= 400ms, got {sw.ElapsedMilliseconds}ms");
    }
}
