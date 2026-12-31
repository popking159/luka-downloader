using System.Net;
using System.Text;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;
using MonoTorrent;
using MonoTorrent.Client;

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

    [Fact]
    public async Task DownloadAsync_LoopbackSeeder_SelectiveFiles_ReportsProgressAndWritesSelectedFilesOnly()
    {
        var releaseName = "LoopbackRelease";
        var seedRoot = Path.Combine(_tempDir, "seed");
        var releaseDir = Path.Combine(seedRoot, releaseName);
        Directory.CreateDirectory(releaseDir);

        var movieBytes = new byte[163840];
        var extraBytes = new byte[65536];
        var notesBytes = new byte[32768];
        new Random(42).NextBytes(movieBytes);
        new Random(43).NextBytes(extraBytes);
        new Random(44).NextBytes(notesBytes);

        await File.WriteAllBytesAsync(Path.Combine(releaseDir, "movie.bin"), movieBytes);
        await File.WriteAllBytesAsync(Path.Combine(releaseDir, "extra.bin"), extraBytes);
        await File.WriteAllBytesAsync(Path.Combine(releaseDir, "notes.txt"), notesBytes);

        var probeListener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probeListener.Start();
        var seederPort = ((IPEndPoint)probeListener.LocalEndpoint).Port;
        probeListener.Stop();

        using var tracker = new MockHttpServer((_, path, _) =>
        {
            var body = $"d8:intervali60e5:peersld2:ip9:127.0.0.14:porti{seederPort}eeee";
            return new MockHttpResponse
            {
                ContentType = "text/plain",
                Body = Encoding.ASCII.GetBytes(body)
            };
        });

        var loopbackTorrentPath = Path.Combine(_tempDir, "loopback.torrent");
        var creator = new TorrentCreator
        {
            Announce = $"{tracker.BaseUrl}/announce",
            PieceLength = 16384
        };
        creator.Create(new TorrentFileSource(releaseDir), loopbackTorrentPath);
        var loadedTorrent = await Torrent.LoadAsync(loopbackTorrentPath);

        var seederCache = Path.Combine(_tempDir, "seeder-cache");
        var seederSettings = new EngineSettingsBuilder
        {
            CacheDirectory = seederCache,
            AllowPortForwarding = false,
            AllowLocalPeerDiscovery = false,
            AutoSaveLoadDhtCache = false,
            AutoSaveLoadFastResume = false,
            AutoSaveLoadMagnetLinkMetadata = false,
            DhtEndPoint = null,
            ListenEndPoints = new Dictionary<string, IPEndPoint>
            {
                { "ipv4", new IPEndPoint(IPAddress.Loopback, seederPort) }
            }
        }.ToSettings();

        using var seederEngine = new ClientEngine(seederSettings);
        var seedManager = await seederEngine.AddAsync(loadedTorrent, seedRoot);
        await seedManager.StartAsync();

        var waitSeedStart = DateTime.UtcNow;
        while (seedManager.State != TorrentState.Seeding && (DateTime.UtcNow - waitSeedStart).TotalSeconds < 15)
            await Task.Delay(100);
        Assert.Equal(TorrentState.Seeding, seedManager.State);
        Assert.True(seederPort > 0);

        var selectedIndices = new List<int>();
        for (var i = 0; i < loadedTorrent.Files.Count; i++)
        {
            var fp = loadedTorrent.Files[i].Path;
            if (fp.EndsWith("movie.bin", StringComparison.OrdinalIgnoreCase) ||
                fp.EndsWith("notes.txt", StringComparison.OrdinalIgnoreCase))
            {
                selectedIndices.Add(i);
            }
        }
        Assert.Equal(2, selectedIndices.Count);

        var outDir = Path.Combine(_tempDir, "dl-out");
        await using var downloader = new TorrentDownloader(Path.Combine(_tempDir, "dl-cache"));
        var item = new DownloadItem
        {
            Url = loopbackTorrentPath,
            SaveDirectory = outDir,
            Protocol = DownloadProtocol.Torrent,
            Category = "Torrents",
            TorrentSelectedFiles = selectedIndices,
            TorrentSeedAfterComplete = false
        };

        var sawPositiveBytes = false;
        var sawPositiveProgress = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await downloader.DownloadAsync(item, new AppSettings(), updated =>
        {
            if (updated.DownloadedBytes > 0) sawPositiveBytes = true;
            if (updated.ProgressPercent > 0) sawPositiveProgress = true;
        }, cts.Token);

        await seederEngine.StopAllAsync();

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(100.0, item.ProgressPercent);
        Assert.True(sawPositiveBytes, "Expected DownloadedBytes > 0 during torrent download");
        Assert.True(sawPositiveProgress, "Expected ProgressPercent > 0 during torrent download");

        var downloadedMovie = Path.Combine(outDir, releaseName, "movie.bin");
        var downloadedNotes = Path.Combine(outDir, releaseName, "notes.txt");
        Assert.True(File.Exists(downloadedMovie));
        Assert.True(File.Exists(downloadedNotes));
        Assert.Equal(movieBytes, await File.ReadAllBytesAsync(downloadedMovie));
        Assert.Equal(notesBytes, await File.ReadAllBytesAsync(downloadedNotes));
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
