using LukaDownloader.Core.Models;
using MonoTorrent;
using MonoTorrent.Client;

namespace LukaDownloader.Core.Engine;

public sealed class TorrentDownloader : IAsyncDisposable
{
    private readonly string _cacheDir;
    private ClientEngine? _engine;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    public TorrentDownloader(string cacheDirectory)
    {
        _cacheDir = cacheDirectory;
        Directory.CreateDirectory(_cacheDir);
    }

    private async Task<ClientEngine> GetEngineAsync(AppSettings settings)
    {
        if (_engine is not null) return _engine;
        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_engine is not null) return _engine;

            var builder = new EngineSettingsBuilder
            {
                CacheDirectory = _cacheDir,
                AllowPortForwarding = true,
                AllowLocalPeerDiscovery = true,
                MaximumDownloadRate = settings.GlobalSpeedLimitEnabled ? (int)Math.Min(int.MaxValue, settings.GlobalSpeedLimitBytes) : 0
            };

            _engine = new ClientEngine(builder.ToSettings());
            return _engine;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        var engine = await GetEngineAsync(settings).ConfigureAwait(false);
        Directory.CreateDirectory(item.SaveDirectory);

        item.Status = DownloadStatus.Probing;
        item.ErrorMessage = null;
        item.Category = "Torrents";
        onProgress?.Invoke(item);

        TorrentManager manager;
        if (item.EffectiveUrl.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            var magnet = MagnetLink.Parse(item.EffectiveUrl);
            manager = await engine.AddAsync(magnet, item.SaveDirectory).ConfigureAwait(false);
        }
        else if (File.Exists(item.EffectiveUrl))
        {
            var torrent = await Torrent.LoadAsync(item.EffectiveUrl).ConfigureAwait(false);
            manager = await engine.AddAsync(torrent, item.SaveDirectory).ConfigureAwait(false);
        }
        else
        {
            // Remote .torrent URL: fetch to temp cache first
            using var http = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(30));
            var torrentBytes = await http.GetByteArrayAsync(item.EffectiveUrl, ct).ConfigureAwait(false);
            var torrent = await Torrent.LoadAsync(torrentBytes).ConfigureAwait(false);
            manager = await engine.AddAsync(torrent, item.SaveDirectory).ConfigureAwait(false);
        }

        // Apply selective file priorities if specified
        if (item.TorrentSelectedFiles is not null && manager.Files.Count > 0)
        {
            var selected = new HashSet<int>(item.TorrentSelectedFiles);
            for (var i = 0; i < manager.Files.Count; i++)
            {
                var priority = selected.Contains(i) ? Priority.Normal : Priority.DoNotDownload;
                await manager.SetFilePriorityAsync(manager.Files[i], priority).ConfigureAwait(false);
            }
        }

        if (string.IsNullOrWhiteSpace(item.FileName))
            item.FileName = manager.Torrent?.Name ?? manager.Name ?? "torrent";

        await manager.StartAsync().ConfigureAwait(false);
        item.Status = DownloadStatus.Downloading;
        item.SupportsResume = true;
        onProgress?.Invoke(item);

        try
        {
            while (manager.State is not (TorrentState.Seeding or TorrentState.Error))
            {
                if (ct.IsCancellationRequested)
                {
                    await manager.PauseAsync().ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }

                // Update per-torrent limit if changed
                var limit = (int)Math.Min(int.MaxValue, Math.Max(0, item.PerDownloadSpeedLimitBytes));
                if (manager.Settings.MaximumDownloadRate != limit)
                {
                    var mgrSettings = new TorrentSettingsBuilder(manager.Settings) { MaximumDownloadRate = limit }.ToSettings();
                    await manager.UpdateSettingsAsync(mgrSettings).ConfigureAwait(false);
                }

                if (manager.Torrent is not null)
                {
                    if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName == "torrent")
                        item.FileName = manager.Torrent.Name;
                    item.TotalBytes = manager.Torrent.Size;
                }

                var progressRatio = Math.Clamp(manager.Progress / 100.0, 0.0, 1.0);
                if (item.TotalBytes > 0)
                    item.DownloadedBytes = (long)(item.TotalBytes * progressRatio);

                item.SpeedBytesPerSec = manager.Monitor.DownloadRate;
                item.TorrentUploadSpeedBytesPerSec = manager.Monitor.UploadRate;
                item.TorrentPeers = manager.Peers.Leechs;
                item.TorrentSeeds = manager.Peers.Seeds;
                item.ActiveConnections = manager.OpenConnections;
                item.EtaSeconds = item.TotalBytes > 0 && item.SpeedBytesPerSec > 1
                    ? (item.TotalBytes - item.DownloadedBytes) / item.SpeedBytesPerSec
                    : -1;

                if (manager.Complete) break;

                onProgress?.Invoke(item);
                await Task.Delay(500, ct).ConfigureAwait(false);
            }

            if (manager.State == TorrentState.Error)
                throw new InvalidOperationException($"Torrent error: {manager.Error?.Reason}");

            item.DownloadedBytes = item.TotalBytes;
            item.Status = DownloadStatus.Completed;
            item.CompletedAt = DateTimeOffset.UtcNow;
            item.SpeedBytesPerSec = 0;
            item.EtaSeconds = 0;
            item.ActiveConnections = 0;
        }
        finally
        {
            try
            {
                await manager.StopAsync().ConfigureAwait(false);
                await engine.RemoveAsync(manager, RemoveMode.CacheDataOnly).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup
            }
            onProgress?.Invoke(item);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_engine is not null)
        {
            await _engine.StopAllAsync().ConfigureAwait(false);
            _engine.Dispose();
            _engine = null;
        }
        _initLock.Dispose();
    }
}
