using System.Collections.Concurrent;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class DownloadManager : IAsyncDisposable
{
    private readonly StateStore _store;
    private readonly List<DownloadItem> _items = [];
    private readonly Lock _itemsLock = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTasks = new();
    private readonly SegmentedHttpDownloader _httpDownloader = new();
    private readonly FtpDownloader _ftpDownloader = new();
    private readonly HlsDownloader _hlsDownloader = new();
    private readonly TorrentDownloader _torrentDownloader;
    private readonly ToolsUpdater _toolsUpdater;
    private readonly YtDlpService _ytDlpService;
    private readonly SpeedLimiter _globalLimiter = new();
    private readonly SchedulerService _scheduler;
    private readonly Timer _saveTimer;
    private bool _dirty;

    public AppSettings Settings { get; private set; } = new();
    public ToolsUpdater Tools => _toolsUpdater;
    public YtDlpService YtDlp => _ytDlpService;
    public SpeedLimiter GlobalLimiter => _globalLimiter;

    public event Action<DownloadItem>? DownloadAdded;
    public event Action<DownloadItem>? DownloadUpdated;
    public event Action<string>? DownloadRemoved;
    public event Action<DownloadItem>? DownloadCompleted;
    public event Action<string>? QueueCompleted;
    public event Action<PostDownloadAction>? PostActionTriggered;

    public DownloadManager(StateStore? store = null)
    {
        _store = store ?? new StateStore();
        _toolsUpdater = new ToolsUpdater(_store.ToolsDirectory);
        _ytDlpService = new YtDlpService(_toolsUpdater);
        _torrentDownloader = new TorrentDownloader(Path.Combine(_store.BaseDirectory, "torrent-cache"));
        _scheduler = new SchedulerService(
            () => Settings.Queues.ToList(),
            q => StartQueue(q.Name),
            q => PauseQueue(q.Name));

        _saveTimer = new Timer(_ =>
        {
            if (_dirty)
            {
                _dirty = false;
                _ = SaveStateAsync();
            }
        }, null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
    }

    public async Task InitializeAsync()
    {
        Settings = await _store.LoadSettingsAsync().ConfigureAwait(false);
        ApplyGlobalSpeedLimit();

        var loaded = await _store.LoadDownloadsAsync().ConfigureAwait(false);
        lock (_itemsLock)
        {
            _items.Clear();
            _items.AddRange(loaded);
        }

        _scheduler.Start();
    }

    public IReadOnlyList<DownloadItem> GetAllItems()
    {
        lock (_itemsLock)
        {
            return _items.ToList();
        }
    }

    public DownloadItem? GetItem(string id)
    {
        lock (_itemsLock)
        {
            return _items.FirstOrDefault(x => x.Id == id);
        }
    }

    public void ApplyGlobalSpeedLimit()
    {
        _globalLimiter.BytesPerSecond = Settings.GlobalSpeedLimitEnabled
            ? Math.Max(0, Settings.GlobalSpeedLimitBytes)
            : 0;
    }

    public async Task UpdateSettingsAsync(AppSettings settings)
    {
        Settings = settings;
        ApplyGlobalSpeedLimit();
        await _store.SaveSettingsAsync(settings).ConfigureAwait(false);
        DispatchQueuedDownloads();
    }

    public static DownloadProtocol DetectProtocol(string url, bool forceVideo = false)
    {
        if (forceVideo) return DownloadProtocol.Video;
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            return DownloadProtocol.Torrent;
        if (url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase))
            return DownloadProtocol.Ftp;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var path = uri.AbsolutePath.ToLowerInvariant();
            if (path.EndsWith(".m3u8") || path.Contains(".m3u8"))
                return DownloadProtocol.Hls;
        }
        return DownloadProtocol.Http;
    }

    public DownloadItem AddDownload(DownloadItem item, bool startNow = true)
    {
        if (string.IsNullOrWhiteSpace(item.Id))
            item.Id = Guid.NewGuid().ToString("N");

        if (string.IsNullOrWhiteSpace(item.SaveDirectory))
        {
            var matched = FilenameResolver.MatchCategory(string.IsNullOrWhiteSpace(item.FileName) ? item.Url : item.FileName, Settings.Categories);
            item.SaveDirectory = matched is not null && !string.IsNullOrWhiteSpace(matched.FolderPath)
                ? matched.FolderPath
                : Settings.DefaultDownloadFolder;
            if (string.IsNullOrWhiteSpace(item.Category) || item.Category == "Other")
                item.Category = matched?.Name ?? "Other";
        }
        else if (string.IsNullOrWhiteSpace(item.Category) || item.Category == "Other")
        {
            item.Category = FilenameResolver.ResolveCategoryName(string.IsNullOrWhiteSpace(item.FileName) ? item.Url : item.FileName, Settings.Categories);
        }

        if (item.ConnectionCount <= 0)
            item.ConnectionCount = Math.Clamp(Settings.MaxConnectionsPerDownload, 1, 32);

        if (string.IsNullOrWhiteSpace(item.QueueName))
            item.QueueName = Settings.Queues.FirstOrDefault()?.Name ?? "Main Queue";

        item.Status = startNow ? DownloadStatus.Queued : DownloadStatus.Paused;

        lock (_itemsLock)
        {
            _items.Insert(0, item);
        }

        _dirty = true;
        DownloadAdded?.Invoke(item);

        if (startNow)
            TryStartItem(item);

        return item;
    }

    public void StartOrResume(string id)
    {
        var item = GetItem(id);
        if (item is null) return;
        if (item.Status == DownloadStatus.Completed) return;
        if (_activeTasks.ContainsKey(id)) return;

        item.Status = DownloadStatus.Queued;
        item.ErrorMessage = null;
        DownloadUpdated?.Invoke(item);
        _dirty = true;

        TryStartItem(item);
    }

    public void Pause(string id)
    {
        var item = GetItem(id);
        if (item is null) return;

        if (_activeTasks.TryRemove(id, out var cts))
        {
            cts.Cancel();
        }

        if (item.Status != DownloadStatus.Completed)
        {
            item.Status = DownloadStatus.Paused;
            item.SpeedBytesPerSec = 0;
            item.EtaSeconds = -1;
            item.ActiveConnections = 0;
            DownloadUpdated?.Invoke(item);
            _dirty = true;
        }
    }

    public void Stop(string id)
    {
        var item = GetItem(id);
        if (item is null) return;

        if (_activeTasks.TryRemove(id, out var cts))
        {
            cts.Cancel();
        }

        if (item.Status != DownloadStatus.Completed)
        {
            item.Status = DownloadStatus.Stopped;
            item.SpeedBytesPerSec = 0;
            item.EtaSeconds = -1;
            item.ActiveConnections = 0;
            DownloadUpdated?.Invoke(item);
            _dirty = true;
        }
    }

    public void PauseAll()
    {
        foreach (var item in GetAllItems())
        {
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Probing or DownloadStatus.Merging)
                Pause(item.Id);
        }
    }

    public void ResumeAll()
    {
        foreach (var item in GetAllItems())
        {
            if (item.Status is DownloadStatus.Paused or DownloadStatus.Stopped or DownloadStatus.Error)
                StartOrResume(item.Id);
        }
    }

    public void StartQueue(string queueName)
    {
        var q = Settings.Queues.FirstOrDefault(x => x.Name.Equals(queueName, StringComparison.OrdinalIgnoreCase));
        if (q is not null) q.IsRunning = true;

        foreach (var item in GetAllItems().Where(x => x.QueueName.Equals(queueName, StringComparison.OrdinalIgnoreCase)))
        {
            if (item.Status is DownloadStatus.Paused or DownloadStatus.Queued or DownloadStatus.Stopped)
            {
                item.Status = DownloadStatus.Queued;
                DownloadUpdated?.Invoke(item);
            }
        }
        DispatchQueuedDownloads();
    }

    public void PauseQueue(string queueName)
    {
        var q = Settings.Queues.FirstOrDefault(x => x.Name.Equals(queueName, StringComparison.OrdinalIgnoreCase));
        if (q is not null) q.IsRunning = false;

        foreach (var item in GetAllItems().Where(x => x.QueueName.Equals(queueName, StringComparison.OrdinalIgnoreCase)))
        {
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Probing or DownloadStatus.Merging)
                Pause(item.Id);
        }
    }

    public void MoveToQueue(string id, string queueName)
    {
        var item = GetItem(id);
        if (item is null) return;
        item.QueueName = queueName;
        DownloadUpdated?.Invoke(item);
        _dirty = true;
    }

    public void RefreshLink(string id, string newUrl, string? newReferer = null, string? newCookies = null)
    {
        var item = GetItem(id);
        if (item is null) return;

        Pause(id);
        item.Url = newUrl.Trim();
        item.FinalUrl = null;
        if (newReferer is not null) item.Referer = newReferer;
        if (newCookies is not null) item.Cookies = newCookies;
        item.ErrorMessage = null;
        DownloadUpdated?.Invoke(item);
        _dirty = true;
    }

    public void Remove(string id, bool deleteFileFromDisk)
    {
        Pause(id);
        DownloadItem? removed;
        lock (_itemsLock)
        {
            removed = _items.FirstOrDefault(x => x.Id == id);
            if (removed is not null)
                _items.Remove(removed);
        }

        if (removed is not null && deleteFileFromDisk)
        {
            try
            {
                if (File.Exists(removed.FullPath)) File.Delete(removed.FullPath);
                if (File.Exists(removed.TempPath)) File.Delete(removed.TempPath);
                var hlsDir = Path.Combine(removed.SaveDirectory, $".luka_hls_{removed.Id}");
                if (Directory.Exists(hlsDir)) Directory.Delete(hlsDir, recursive: true);
            }
            catch
            {
                // Ignore IO lock errors during delete
            }
        }

        _dirty = true;
        DownloadRemoved?.Invoke(id);
    }

    public void DispatchQueuedDownloads()
    {
        var all = GetAllItems();
        var activeGlobal = _activeTasks.Count;
        var globalMax = Math.Max(1, Settings.MaxConcurrentDownloads);

        foreach (var item in all.Where(x => x.Status == DownloadStatus.Queued).Reverse())
        {
            if (activeGlobal >= globalMax) break;
            var queueCfg = Settings.Queues.FirstOrDefault(q => q.Name.Equals(item.QueueName, StringComparison.OrdinalIgnoreCase));
            if (queueCfg is not null)
            {
                if (!queueCfg.IsRunning) continue;
                var activeInQueue = all.Count(x => x.QueueName.Equals(queueCfg.Name, StringComparison.OrdinalIgnoreCase) && _activeTasks.ContainsKey(x.Id));
                if (activeInQueue >= Math.Max(1, queueCfg.MaxConcurrentDownloads)) continue;
            }

            if (TryStartItem(item, bypassQueueCheck: true))
                activeGlobal++;
        }
    }

    private bool TryStartItem(DownloadItem item, bool bypassQueueCheck = false)
    {
        if (_activeTasks.ContainsKey(item.Id)) return false;

        if (!bypassQueueCheck)
        {
            if (_activeTasks.Count >= Math.Max(1, Settings.MaxConcurrentDownloads))
                return false;
        }

        var cts = new CancellationTokenSource();
        if (!_activeTasks.TryAdd(item.Id, cts))
        {
            cts.Dispose();
            return false;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                void Notify(DownloadItem updated)
                {
                    _dirty = true;
                    DownloadUpdated?.Invoke(updated);
                }

                switch (item.Protocol)
                {
                    case DownloadProtocol.Ftp:
                        await _ftpDownloader.DownloadAsync(item, Settings, _globalLimiter, Notify, cts.Token).ConfigureAwait(false);
                        break;
                    case DownloadProtocol.Hls:
                        var ffmpeg = File.Exists(_toolsUpdater.FfmpegPath) ? _toolsUpdater.FfmpegPath : null;
                        await _hlsDownloader.DownloadAsync(item, Settings, ffmpeg, _globalLimiter, Notify, cts.Token).ConfigureAwait(false);
                        break;
                    case DownloadProtocol.Video:
                        await _ytDlpService.DownloadAsync(item, Settings, Notify, cts.Token).ConfigureAwait(false);
                        break;
                    case DownloadProtocol.Torrent:
                        await _torrentDownloader.DownloadAsync(item, Settings, Notify, cts.Token).ConfigureAwait(false);
                        break;
                    case DownloadProtocol.Http:
                    default:
                        await _httpDownloader.DownloadAsync(item, Settings, _globalLimiter, Notify, cts.Token).ConfigureAwait(false);
                        break;
                }

                // Auto-verify expected checksum if provided
                if (item.Status == DownloadStatus.Completed && !string.IsNullOrWhiteSpace(item.ExpectedChecksum) && File.Exists(item.FullPath))
                {
                    var res = await ChecksumService.VerifyAsync(item.FullPath, item.ChecksumAlgorithm ?? "SHA256", item.ExpectedChecksum, ct: CancellationToken.None).ConfigureAwait(false);
                    item.ComputedChecksum = res.ComputedHash;
                    if (res.IsMatch == false)
                        item.ErrorMessage = $"Checksum mismatch ({res.Algorithm})";
                }

                if (item.Status == DownloadStatus.Completed)
                {
                    DownloadCompleted?.Invoke(item);
                    CheckQueueCompletion(item.QueueName);
                }
            }
            catch (OperationCanceledException)
            {
                if (item.Status != DownloadStatus.Stopped)
                    item.Status = DownloadStatus.Paused;
                item.SpeedBytesPerSec = 0;
                item.EtaSeconds = -1;
                item.ActiveConnections = 0;
            }
            catch (Exception ex)
            {
                item.Status = DownloadStatus.Error;
                item.ErrorMessage = ex.Message;
                item.SpeedBytesPerSec = 0;
                item.EtaSeconds = -1;
                item.ActiveConnections = 0;
            }
            finally
            {
                _activeTasks.TryRemove(item.Id, out _);
                cts.Dispose();
                _dirty = true;
                DownloadUpdated?.Invoke(item);
                DispatchQueuedDownloads();
            }
        });

        return true;
    }

    private void CheckQueueCompletion(string queueName)
    {
        var all = GetAllItems();
        var remaining = all.Where(x => x.QueueName.Equals(queueName, StringComparison.OrdinalIgnoreCase))
            .Any(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Probing or DownloadStatus.Merging);

        if (remaining) return;

        QueueCompleted?.Invoke(queueName);

        var q = Settings.Queues.FirstOrDefault(x => x.Name.Equals(queueName, StringComparison.OrdinalIgnoreCase));
        if (q is not null && q.PostAction != PostDownloadAction.None)
        {
            PostActionTriggered?.Invoke(q.PostAction);
            return;
        }

        var anyGlobalRemaining = all.Any(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Probing or DownloadStatus.Merging);
        if (!anyGlobalRemaining && Settings.PostDownloadAction != PostDownloadAction.None)
        {
            PostActionTriggered?.Invoke(Settings.PostDownloadAction);
        }
    }

    public Task<TorrentProbeResult> ProbeTorrentAsync(string target, CancellationToken ct = default)
        => _torrentDownloader.ProbeAsync(target, Settings, ct);

    public Task<TorrentLiveSnapshot?> GetTorrentSnapshotAsync(string itemId)
    {
        var item = GetItem(itemId);
        if (item is null || item.Protocol != DownloadProtocol.Torrent)
            return Task.FromResult<TorrentLiveSnapshot?>(null);
        return _torrentDownloader.GetSnapshotAsync(item)!;
    }

    public async Task SetTorrentFilePriorityAsync(string itemId, int fileIndex, string priorityName)
    {
        var item = GetItem(itemId);
        if (item is null) return;

        var updatedSelection = await _torrentDownloader.SetFilePriorityAsync(itemId, fileIndex, priorityName, item).ConfigureAwait(false);
        item.TorrentSelectedFiles = updatedSelection;
        _dirty = true;
        DownloadUpdated?.Invoke(item);
    }

    public Task AddTorrentTrackerAsync(string itemId, string trackerUrl)
        => _torrentDownloader.AddTrackerAsync(itemId, trackerUrl);

    public Task ForceTorrentAnnounceAsync(string itemId)
        => _torrentDownloader.ForceAnnounceAsync(itemId);

    public Task ForceTorrentRecheckAsync(string itemId)
        => _torrentDownloader.ForceHashCheckAsync(itemId);

    public async Task UpdateTorrentLimitsAsync(string itemId, long dlBytesPerSec, long ulBytesPerSec)
    {
        var item = GetItem(itemId);
        if (item is not null)
        {
            item.PerDownloadSpeedLimitBytes = Math.Max(0, dlBytesPerSec);
            item.TorrentUploadSpeedLimitBytes = Math.Max(0, ulBytesPerSec);
            _dirty = true;
        }
        await _torrentDownloader.UpdateLimitsAsync(itemId, dlBytesPerSec, ulBytesPerSec).ConfigureAwait(false);
    }

    public Task SaveStateAsync() => _store.SaveDownloadsAsync(GetAllItems());

    public async ValueTask DisposeAsync()
    {
        _scheduler.Stop();
        _scheduler.Dispose();
        await _saveTimer.DisposeAsync().ConfigureAwait(false);

        foreach (var kv in _activeTasks)
        {
            kv.Value.Cancel();
        }
        await Task.Delay(150).ConfigureAwait(false);
        await SaveStateAsync().ConfigureAwait(false);
        await _store.SaveSettingsAsync(Settings).ConfigureAwait(false);
        await _torrentDownloader.DisposeAsync().ConfigureAwait(false);
    }
}
