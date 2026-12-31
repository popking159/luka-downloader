namespace LukaDownloader.Core.Models;

public enum DownloadProtocol
{
    Http,
    Ftp,
    Hls,
    Video,
    Torrent
}

public enum DownloadStatus
{
    Queued,
    Probing,
    Downloading,
    Merging,
    Paused,
    Completed,
    Error,
    Stopped
}

public class DownloadSegment
{
    public int Index { get; set; }
    public long Start { get; set; }
    public long End { get; set; }
    public long Downloaded { get; set; }
    public bool IsCompleted { get; set; }

    public long TotalLength => End >= Start ? (End - Start) + 1 : 0;
    public long CurrentOffset => Start + Downloaded;
    public double ProgressPercent => TotalLength > 0 ? Math.Clamp((double)Downloaded / TotalLength * 100.0, 0.0, 100.0) : (IsCompleted ? 100.0 : 0.0);
}

public class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string? FinalUrl { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string SaveDirectory { get; set; } = string.Empty;
    public string FullPath => string.IsNullOrWhiteSpace(FileName)
        ? SaveDirectory
        : Path.Combine(SaveDirectory, FileName);
    public string TempPath => $"{FullPath}.luka.part";

    public DownloadProtocol Protocol { get; set; } = DownloadProtocol.Http;
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;

    public long TotalBytes { get; set; } = -1;
    public long DownloadedBytes { get; set; }
    public double SpeedBytesPerSec { get; set; }
    public double EtaSeconds { get; set; } = -1;
    public bool SupportsResume { get; set; }
    public int ConnectionCount { get; set; } = 8;
    public int ActiveConnections { get; set; }
    public List<DownloadSegment> Segments { get; set; } = [];

    public string Category { get; set; } = "Other";
    public string QueueName { get; set; } = "Main Queue";
    public long PerDownloadSpeedLimitBytes { get; set; }

    public Dictionary<string, string> CustomHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Cookies { get; set; }
    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }

    public string? ExpectedChecksum { get; set; }
    public string? ChecksumAlgorithm { get; set; } = "SHA256";
    public string? ComputedChecksum { get; set; }

    // Video / yt-dlp options
    public string? VideoFormatId { get; set; }
    public bool AudioOnly { get; set; }
    public string? AudioFormat { get; set; } = "mp3";
    public string? ClipStart { get; set; }
    public string? ClipEnd { get; set; }
    public string? SubtitleLangs { get; set; }
    public bool EmbedThumbnail { get; set; }
    public bool EmbedSubtitles { get; set; }

    // HLS options
    public int? HlsSelectedBandwidth { get; set; }
    public int HlsCompletedSegments { get; set; }
    public int HlsTotalSegments { get; set; }

    // Torrent options
    public List<int>? TorrentSelectedFiles { get; set; }
    public int TorrentPeers { get; set; }
    public int TorrentSeeds { get; set; }
    public double TorrentUploadSpeedBytesPerSec { get; set; }
    public long TorrentUploadSpeedLimitBytes { get; set; }
    public bool TorrentSeedAfterComplete { get; set; }

    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

    public double ProgressPercent
    {
        get
        {
            if (Status == DownloadStatus.Completed) return 100.0;
            if (TotalBytes > 0) return Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0.0, 100.0);
            if (HlsTotalSegments > 0) return Math.Clamp((double)HlsCompletedSegments / HlsTotalSegments * 100.0, 0.0, 100.0);
            return 0.0;
        }
    }

    public string EffectiveUrl => string.IsNullOrWhiteSpace(FinalUrl) ? Url : FinalUrl;
}
