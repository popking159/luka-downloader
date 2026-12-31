namespace LukaDownloader.Core.Models;

public class MediaFormatInfo
{
    public string FormatId { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string Resolution { get; set; } = string.Empty;
    public int? Height { get; set; }
    public int? Width { get; set; }
    public double? Fps { get; set; }
    public long? FileSizeBytes { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public double? BitrateKbps { get; set; }
    public bool HasVideo { get; set; }
    public bool HasAudio { get; set; }
    public string DisplayLabel { get; set; } = string.Empty;
}

public class PlaylistEntryInfo
{
    public int Index { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public double? DurationSeconds { get; set; }
    public bool IsSelected { get; set; } = true;
}

public class MediaInfo
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Uploader { get; set; }
    public string? ThumbnailUrl { get; set; }
    public double? DurationSeconds { get; set; }
    public bool IsPlaylist { get; set; }
    public List<MediaFormatInfo> Formats { get; set; } = [];
    public List<string> SubtitleLanguages { get; set; } = [];
    public List<PlaylistEntryInfo> PlaylistEntries { get; set; } = [];
}

public class GrabberResult
{
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string Category { get; set; } = "Other";
    public string LinkText { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public bool IsSelected { get; set; } = true;
}
