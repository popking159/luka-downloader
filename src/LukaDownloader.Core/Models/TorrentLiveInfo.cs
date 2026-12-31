namespace LukaDownloader.Core.Models;

public sealed class TorrentProbeFile
{
    public int Index { get; set; }
    public string Path { get; set; } = string.Empty;
    public long LengthBytes { get; set; }
    public bool IsSelected { get; set; } = true;
}

public sealed class TorrentProbeResult
{
    public string Name { get; set; } = string.Empty;
    public string InfoHash { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public string? Comment { get; set; }
    public string? CreatedBy { get; set; }
    public string? CachedTorrentPath { get; set; }
    public List<TorrentProbeFile> Files { get; set; } = [];
}

public sealed class TorrentFileEntry
{
    public int Index { get; set; }
    public string Path { get; set; } = string.Empty;
    public long LengthBytes { get; set; }
    public long BytesDownloaded { get; set; }
    public double ProgressPercent { get; set; }
    public string Priority { get; set; } = "Normal";
}

public sealed class TorrentPeerEntry
{
    public string Endpoint { get; set; } = string.Empty;
    public string Client { get; set; } = string.Empty;
    public double ProgressPercent { get; set; }
    public double DownloadSpeedBytesPerSec { get; set; }
    public double UploadSpeedBytesPerSec { get; set; }
    public string Direction { get; set; } = string.Empty;
    public string Flags { get; set; } = string.Empty;
    public bool IsSeeder { get; set; }
}

public sealed class TorrentTrackerEntry
{
    public int Tier { get; set; }
    public string Url { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Seeds { get; set; }
    public int Leechers { get; set; }
    public int Downloaded { get; set; }
    public string LastUpdated { get; set; } = "—";
    public string Message { get; set; } = string.Empty;
}

public sealed class TorrentLiveSnapshot
{
    public string DownloadId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string InfoHashV1 { get; set; } = string.Empty;
    public string InfoHashV2 { get; set; } = string.Empty;
    public string MagnetUri { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public double ProgressPercent { get; set; }
    public long TotalBytes { get; set; }
    public long DownloadedBytes { get; set; }
    public long UploadedBytes { get; set; }
    public double ShareRatio { get; set; }
    public double DownloadSpeedBytesPerSec { get; set; }
    public double UploadSpeedBytesPerSec { get; set; }
    public double EtaSeconds { get; set; } = -1;
    public int ConnectedSeeds { get; set; }
    public int ConnectedLeechers { get; set; }
    public int OpenConnections { get; set; }
    public int PieceCount { get; set; }
    public int PieceLength { get; set; }
    public int CompletedPieces { get; set; }
    public int HashFails { get; set; }
    public bool[] PieceMapSample { get; set; } = [];
    public string SavePath { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public int DhtNodes { get; set; }
    public long MaxDownloadLimitBytes { get; set; }
    public long MaxUploadLimitBytes { get; set; }
    public bool SeedAfterComplete { get; set; }
    public bool IsActiveEngineLoaded { get; set; }
    public string? ErrorMessage { get; set; }

    public List<TorrentFileEntry> Files { get; set; } = [];
    public List<TorrentPeerEntry> Peers { get; set; } = [];
    public List<TorrentTrackerEntry> Trackers { get; set; } = [];
}
