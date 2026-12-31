using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;
using MonoTorrent;

namespace LukaDownloader.Tests;

public sealed class TorrentSelectionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _torrentPath;

    public TorrentSelectionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"luka-torrent-test-{Guid.NewGuid():N}");
        var contentDir = Path.Combine(_tempDir, "SampleRelease");
        Directory.CreateDirectory(contentDir);

        File.WriteAllBytes(Path.Combine(contentDir, "video.mp4"), new byte[2048]);
        File.WriteAllBytes(Path.Combine(contentDir, "subs.srt"), new byte[512]);
        File.WriteAllBytes(Path.Combine(contentDir, "readme.txt"), new byte[256]);

        _torrentPath = Path.Combine(_tempDir, "sample.torrent");
        var creator = new TorrentCreator
        {
            Announce = "http://127.0.0.1:6969/announce",
            Comment = "Luka unit test torrent",
            CreatedBy = "LukaDownloader.Tests",
            PieceLength = 16384
        };
        creator.Create(new TorrentFileSource(contentDir), _torrentPath);
    }

    [Fact]
    public async Task ProbeAsync_LocalTorrent_ListsAllFilesWithAccurateSizes()
    {
        var store = new StateStore(Path.Combine(_tempDir, "state-1"));
        await using var manager = new DownloadManager(store);

        var result = await manager.ProbeTorrentAsync(_torrentPath);

        Assert.Equal("SampleRelease", result.Name);
        Assert.False(string.IsNullOrWhiteSpace(result.InfoHash));
        Assert.Equal(2816, result.TotalBytes);
        Assert.Equal(3, result.Files.Count);
        Assert.All(result.Files, f => Assert.True(f.IsSelected));
        Assert.Contains(result.Files, f => f.Path.EndsWith("video.mp4", StringComparison.OrdinalIgnoreCase) && f.LengthBytes == 2048);
        Assert.Contains(result.Files, f => f.Path.EndsWith("subs.srt", StringComparison.OrdinalIgnoreCase) && f.LengthBytes == 512);
        Assert.Contains(result.Files, f => f.Path.EndsWith("readme.txt", StringComparison.OrdinalIgnoreCase) && f.LengthBytes == 256);
    }

    [Fact]
    public async Task ProbeAsync_HttpTorrentUrl_DownloadsCachesAndListsFiles()
    {
        var torrentBytes = await File.ReadAllBytesAsync(_torrentPath);
        using var server = new MockHttpServer((_, path, _) =>
        {
            if (path == "/sample.torrent")
                return new MockHttpResponse { ContentType = "application/x-bittorrent", Body = torrentBytes };
            return new MockHttpResponse { StatusCode = 404, Reason = "Not Found" };
        });

        var store = new StateStore(Path.Combine(_tempDir, "state-2"));
        await using var manager = new DownloadManager(store);

        var result = await manager.ProbeTorrentAsync($"{server.BaseUrl}/sample.torrent");

        Assert.Equal(3, result.Files.Count);
        Assert.Equal(2816, result.TotalBytes);
        Assert.False(string.IsNullOrWhiteSpace(result.CachedTorrentPath));
        Assert.True(File.Exists(result.CachedTorrentPath));
    }

    [Fact]
    public async Task GetSnapshotAsync_OfflineWithSelectedFiles_ReflectsNormalAndDoNotDownload()
    {
        var store = new StateStore(Path.Combine(_tempDir, "state-3"));
        await using var manager = new DownloadManager(store);

        var item = manager.AddDownload(new DownloadItem
        {
            Url = _torrentPath,
            SaveDirectory = Path.Combine(_tempDir, "out-3"),
            Protocol = DownloadProtocol.Torrent,
            Category = "Torrents",
            TorrentSelectedFiles = [0, 2]
        }, startNow: false);

        var snap = await manager.GetTorrentSnapshotAsync(item.Id);

        Assert.NotNull(snap);
        Assert.Equal(3, snap.Files.Count);
        Assert.Equal("Normal", snap.Files[0].Priority);
        Assert.Equal("DoNotDownload", snap.Files[1].Priority);
        Assert.Equal("Normal", snap.Files[2].Priority);
    }

    [Fact]
    public async Task SetTorrentFilePriorityAsync_Offline_PersistsUpdatedSelection()
    {
        var store = new StateStore(Path.Combine(_tempDir, "state-4"));
        await using var manager = new DownloadManager(store);

        var item = manager.AddDownload(new DownloadItem
        {
            Url = _torrentPath,
            SaveDirectory = Path.Combine(_tempDir, "out-4"),
            Protocol = DownloadProtocol.Torrent,
            Category = "Torrents",
            TorrentSelectedFiles = [0, 2]
        }, startNow: false);

        await manager.SetTorrentFilePriorityAsync(item.Id, 1, "Normal");
        await manager.SetTorrentFilePriorityAsync(item.Id, 2, "DoNotDownload");

        Assert.NotNull(item.TorrentSelectedFiles);
        Assert.Equal([0, 1], item.TorrentSelectedFiles);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }
}
