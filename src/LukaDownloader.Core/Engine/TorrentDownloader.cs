using System.Collections.Concurrent;
using LukaDownloader.Core.Models;
using MonoTorrent;
using MonoTorrent.Client;

namespace LukaDownloader.Core.Engine;

public sealed class TorrentDownloader : IAsyncDisposable
{
    private readonly string _cacheDir;
    private ClientEngine? _engine;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TorrentManager> _managers = new(StringComparer.Ordinal);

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
            using var http = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(30));
            var torrentBytes = await http.GetByteArrayAsync(item.EffectiveUrl, ct).ConfigureAwait(false);
            var torrent = await Torrent.LoadAsync(torrentBytes).ConfigureAwait(false);
            manager = await engine.AddAsync(torrent, item.SaveDirectory).ConfigureAwait(false);
        }

        _managers[item.Id] = manager;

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

        // Apply initial per-torrent speed limits
        await ApplyManagerLimitsAsync(manager, item.PerDownloadSpeedLimitBytes, item.TorrentUploadSpeedLimitBytes).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(item.FileName))
            item.FileName = manager.Torrent?.Name ?? manager.Name ?? "torrent";

        await manager.StartAsync().ConfigureAwait(false);
        item.Status = DownloadStatus.Downloading;
        item.SupportsResume = true;
        onProgress?.Invoke(item);

        var markedCompleted = false;
        try
        {
            while (manager.State is not TorrentState.Error)
            {
                if (ct.IsCancellationRequested)
                {
                    await manager.PauseAsync().ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }

                // Sync live per-torrent DL/UL speed limits
                var dlLimit = (int)Math.Min(int.MaxValue, Math.Max(0, item.PerDownloadSpeedLimitBytes));
                var ulLimit = (int)Math.Min(int.MaxValue, Math.Max(0, item.TorrentUploadSpeedLimitBytes));
                if (manager.Settings.MaximumDownloadRate != dlLimit || manager.Settings.MaximumUploadRate != ulLimit)
                {
                    await ApplyManagerLimitsAsync(manager, dlLimit, ulLimit).ConfigureAwait(false);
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
                item.EtaSeconds = item.TotalBytes > 0 && item.SpeedBytesPerSec > 1 && !manager.Complete
                    ? (item.TotalBytes - item.DownloadedBytes) / item.SpeedBytesPerSec
                    : -1;

                if (manager.Complete || manager.State == TorrentState.Seeding)
                {
                    if (!markedCompleted)
                    {
                        markedCompleted = true;
                        item.DownloadedBytes = item.TotalBytes;
                        item.CompletedAt = DateTimeOffset.UtcNow;
                    }

                    if (!item.TorrentSeedAfterComplete)
                        break;

                    item.Status = DownloadStatus.Completed;
                    item.EtaSeconds = 0;
                }

                onProgress?.Invoke(item);
                await Task.Delay(500, ct).ConfigureAwait(false);
            }

            if (manager.State == TorrentState.Error)
                throw new InvalidOperationException($"Torrent error: {manager.Error?.Reason}");

            item.DownloadedBytes = item.TotalBytes;
            item.Status = DownloadStatus.Completed;
            item.CompletedAt ??= DateTimeOffset.UtcNow;
            item.SpeedBytesPerSec = 0;
            item.TorrentUploadSpeedBytesPerSec = 0;
            item.EtaSeconds = 0;
            item.ActiveConnections = 0;
        }
        finally
        {
            _managers.TryRemove(item.Id, out _);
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

    public async Task<TorrentLiveSnapshot> GetSnapshotAsync(DownloadItem item)
    {
        var snapshot = new TorrentLiveSnapshot
        {
            DownloadId = item.Id,
            Name = string.IsNullOrWhiteSpace(item.FileName) ? item.Url : item.FileName,
            State = item.Status.ToString(),
            ProgressPercent = item.ProgressPercent,
            TotalBytes = Math.Max(0, item.TotalBytes),
            DownloadedBytes = Math.Max(0, item.DownloadedBytes),
            DownloadSpeedBytesPerSec = item.SpeedBytesPerSec,
            UploadSpeedBytesPerSec = item.TorrentUploadSpeedBytesPerSec,
            EtaSeconds = item.EtaSeconds,
            ConnectedSeeds = item.TorrentSeeds,
            ConnectedLeechers = item.TorrentPeers,
            OpenConnections = item.ActiveConnections,
            SavePath = item.SaveDirectory,
            MagnetUri = item.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? item.Url : string.Empty,
            MaxDownloadLimitBytes = item.PerDownloadSpeedLimitBytes,
            MaxUploadLimitBytes = item.TorrentUploadSpeedLimitBytes,
            SeedAfterComplete = item.TorrentSeedAfterComplete,
            IsActiveEngineLoaded = false,
            ErrorMessage = item.ErrorMessage,
            DhtNodes = _engine?.Dht?.NodeCount ?? 0
        };

        if (!_managers.TryGetValue(item.Id, out var manager))
            return snapshot;

        snapshot.IsActiveEngineLoaded = true;
        snapshot.Name = manager.Torrent?.Name ?? manager.Name ?? snapshot.Name;
        snapshot.State = manager.State.ToString();
        snapshot.ProgressPercent = manager.Progress;
        snapshot.TotalBytes = manager.Torrent?.Size ?? snapshot.TotalBytes;
        snapshot.DownloadedBytes = manager.Monitor.DataBytesReceived;
        snapshot.UploadedBytes = manager.Monitor.DataBytesSent;
        snapshot.ShareRatio = snapshot.DownloadedBytes > 0
            ? (double)snapshot.UploadedBytes / snapshot.DownloadedBytes
            : 0.0;
        snapshot.DownloadSpeedBytesPerSec = manager.Monitor.DownloadRate;
        snapshot.UploadSpeedBytesPerSec = manager.Monitor.UploadRate;
        snapshot.ConnectedSeeds = manager.Peers.Seeds;
        snapshot.ConnectedLeechers = manager.Peers.Leechs;
        snapshot.OpenConnections = manager.OpenConnections;
        snapshot.SavePath = manager.SavePath;
        snapshot.Comment = manager.Torrent?.Comment ?? string.Empty;
        snapshot.CreatedBy = manager.Torrent?.CreatedBy ?? string.Empty;
        snapshot.InfoHashV1 = manager.InfoHashes?.V1?.ToHex() ?? string.Empty;
        snapshot.InfoHashV2 = manager.InfoHashes?.V2?.ToHex() ?? string.Empty;
        snapshot.MagnetUri = manager.MagnetLink?.ToV1String() ?? snapshot.MagnetUri;
        snapshot.MaxDownloadLimitBytes = manager.Settings.MaximumDownloadRate;
        snapshot.MaxUploadLimitBytes = manager.Settings.MaximumUploadRate;
        if (manager.Error is not null)
            snapshot.ErrorMessage = manager.Error.Reason.ToString();

        // Piece map sampling (up to 120 buckets for fast UI rendering)
        if (manager.Torrent is not null && manager.Bitfield is { Length: > 0 } bf)
        {
            snapshot.PieceCount = bf.Length;
            snapshot.PieceLength = manager.Torrent.PieceLength;
            snapshot.CompletedPieces = bf.TrueCount;

            var bucketCount = Math.Min(120, bf.Length);
            var sample = new bool[bucketCount];
            for (var b = 0; b < bucketCount; b++)
            {
                var startIdx = (int)((long)b * bf.Length / bucketCount);
                var endIdx = (int)((long)(b + 1) * bf.Length / bucketCount);
                var allDone = true;
                for (var p = startIdx; p < Math.Max(startIdx + 1, endIdx); p++)
                {
                    if (!bf[p])
                    {
                        allDone = false;
                        break;
                    }
                }
                sample[b] = allDone;
            }
            snapshot.PieceMapSample = sample;
        }

        // Files & Priorities
        for (var i = 0; i < manager.Files.Count; i++)
        {
            var f = manager.Files[i];
            var downloaded = f.BytesDownloaded();
            snapshot.Files.Add(new TorrentFileEntry
            {
                Index = i,
                Path = f.Path,
                LengthBytes = f.Length,
                BytesDownloaded = downloaded,
                ProgressPercent = f.Length > 0 ? Math.Clamp((double)downloaded / f.Length * 100.0, 0.0, 100.0) : 100.0,
                Priority = f.Priority.ToString()
            });
        }

        // Live Connected Peers
        try
        {
            var peers = await manager.GetPeersAsync().ConfigureAwait(false);
            foreach (var peer in peers)
            {
                var flags = new List<string>(5);
                if (peer.IsSeeder) flags.Add("Seed");
                if (peer.IsChoking) flags.Add("PeerChoke");
                if (peer.AmChoking) flags.Add("MeChoke");
                if (peer.IsInterested) flags.Add("PeerInt");
                if (peer.AmInterested) flags.Add("MeInt");

                snapshot.Peers.Add(new TorrentPeerEntry
                {
                    Endpoint = peer.Uri?.Authority ?? peer.ToString() ?? "",
                    Client = peer.ClientApp.ShortId ?? peer.ClientApp.Client.ToString(),
                    ProgressPercent = peer.BitField is { Length: > 0 } ? peer.BitField.PercentComplete : 0,
                    DownloadSpeedBytesPerSec = peer.Monitor.DownloadRate,
                    UploadSpeedBytesPerSec = peer.Monitor.UploadRate,
                    Direction = peer.IsSeeder ? "Seed → Me" : "Peer",
                    Flags = string.Join(", ", flags),
                    IsSeeder = peer.IsSeeder
                });
            }
        }
        catch
        {
            // Ignore transient snapshot race while peer list updates
        }

        // Trackers
        try
        {
            var tierIdx = 1;
            foreach (var tier in manager.TrackerManager.Tiers)
            {
                foreach (var tracker in tier.Trackers)
                {
                    snapshot.Trackers.Add(new TorrentTrackerEntry
                    {
                        Tier = tierIdx,
                        Url = tracker.Uri?.ToString() ?? "",
                        Status = tracker.Status.ToString(),
                        Seeds = 0,
                        Leechers = 0,
                        Downloaded = 0,
                        LastUpdated = tracker.TimeSinceLastAnnounce == TimeSpan.MaxValue
                            ? "—"
                            : $"{(int)tracker.TimeSinceLastAnnounce.TotalSeconds}s ago",
                        Message = string.IsNullOrWhiteSpace(tracker.FailureMessage) ? tracker.WarningMessage ?? "" : tracker.FailureMessage
                    });
                }
                tierIdx++;
            }
        }
        catch
        {
            // Ignore transient tracker list race
        }

        return snapshot;
    }

    public async Task SetFilePriorityAsync(string itemId, int fileIndex, string priorityName)
    {
        if (!_managers.TryGetValue(itemId, out var manager)) return;
        if (fileIndex < 0 || fileIndex >= manager.Files.Count) return;

        if (!Enum.TryParse<Priority>(priorityName, ignoreCase: true, out var priority))
            priority = Priority.Normal;

        await manager.SetFilePriorityAsync(manager.Files[fileIndex], priority).ConfigureAwait(false);
    }

    public async Task AddTrackerAsync(string itemId, string trackerUrl)
    {
        if (!_managers.TryGetValue(itemId, out var manager))
            throw new InvalidOperationException("Start the torrent first before adding live trackers.");

        if (!Uri.TryCreate(trackerUrl.Trim(), UriKind.Absolute, out var uri))
            throw new ArgumentException("Invalid tracker URL.");

        await manager.TrackerManager.AddTrackerAsync(uri).ConfigureAwait(false);
        await manager.TrackerManager.AnnounceAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task ForceAnnounceAsync(string itemId)
    {
        if (!_managers.TryGetValue(itemId, out var manager)) return;
        await manager.TrackerManager.AnnounceAsync(CancellationToken.None).ConfigureAwait(false);
        await manager.DhtAnnounceAsync().ConfigureAwait(false);
        await manager.LocalPeerAnnounceAsync().ConfigureAwait(false);
    }

    public async Task ForceHashCheckAsync(string itemId)
    {
        if (!_managers.TryGetValue(itemId, out var manager)) return;
        await manager.HashCheckAsync(autoStart: true).ConfigureAwait(false);
    }

    public async Task UpdateLimitsAsync(string itemId, long dlBytesPerSec, long ulBytesPerSec)
    {
        if (!_managers.TryGetValue(itemId, out var manager)) return;
        await ApplyManagerLimitsAsync(manager, dlBytesPerSec, ulBytesPerSec).ConfigureAwait(false);
    }

    private static Task ApplyManagerLimitsAsync(TorrentManager manager, long dlBytesPerSec, long ulBytesPerSec)
    {
        var updated = new TorrentSettingsBuilder(manager.Settings)
        {
            MaximumDownloadRate = (int)Math.Min(int.MaxValue, Math.Max(0, dlBytesPerSec)),
            MaximumUploadRate = (int)Math.Min(int.MaxValue, Math.Max(0, ulBytesPerSec))
        }.ToSettings();
        return manager.UpdateSettingsAsync(updated);
    }

    public async ValueTask DisposeAsync()
    {
        _managers.Clear();
        if (_engine is not null)
        {
            await _engine.StopAllAsync().ConfigureAwait(false);
            _engine.Dispose();
            _engine = null;
        }
        _initLock.Dispose();
    }
}
