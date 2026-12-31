using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public static partial class FilenameResolver
{
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly Dictionary<string, string> MimeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["video/mp4"] = ".mp4",
        ["video/webm"] = ".webm",
        ["video/x-matroska"] = ".mkv",
        ["video/quicktime"] = ".mov",
        ["video/x-msvideo"] = ".avi",
        ["application/vnd.apple.mpegurl"] = ".m3u8",
        ["application/x-mpegurl"] = ".m3u8",
        ["audio/mpeg"] = ".mp3",
        ["audio/mp4"] = ".m4a",
        ["audio/ogg"] = ".ogg",
        ["audio/flac"] = ".flac",
        ["audio/wav"] = ".wav",
        ["audio/x-wav"] = ".wav",
        ["audio/opus"] = ".opus",
        ["application/pdf"] = ".pdf",
        ["application/zip"] = ".zip",
        ["application/x-zip-compressed"] = ".zip",
        ["application/x-rar-compressed"] = ".rar",
        ["application/x-7z-compressed"] = ".7z",
        ["application/gzip"] = ".gz",
        ["application/x-bittorrent"] = ".torrent",
        ["application/octet-stream"] = "",
        ["image/jpeg"] = ".jpg",
        ["image/png"] = ".png",
        ["image/gif"] = ".gif",
        ["image/webp"] = ".webp",
        ["image/svg+xml"] = ".svg",
        ["text/plain"] = ".txt",
        ["text/html"] = ".html",
        ["application/json"] = ".json",
        ["application/msword"] = ".doc",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.ms-excel"] = ".xls",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.ms-powerpoint"] = ".ppt",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
        ["application/vnd.android.package-archive"] = ".apk",
        ["application/x-msdownload"] = ".exe",
        ["application/x-msi"] = ".msi"
    };

    public static string Resolve(string url, string? contentDispositionHeader = null, string? contentType = null, string? preferredName = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredName))
            return Sanitize(preferredName);

        var fromCd = ParseContentDisposition(contentDispositionHeader);
        if (!string.IsNullOrWhiteSpace(fromCd))
            return EnsureExtension(Sanitize(fromCd), contentType);

        var fromUrl = ExtractFromUrl(url);
        if (!string.IsNullOrWhiteSpace(fromUrl))
            return EnsureExtension(Sanitize(fromUrl), contentType);

        var ext = GetExtensionForMime(contentType);
        return $"download{ext}";
    }

    public static string? ParseContentDisposition(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;

        // First try RFC 5987 filename*=UTF-8''...
        var starMatch = FilenameStarRegex().Match(header);
        if (starMatch.Success)
        {
            var encoded = starMatch.Groups[1].Value.Trim().Trim('"');
            try
            {
                var decoded = Uri.UnescapeDataString(encoded);
                if (!string.IsNullOrWhiteSpace(decoded))
                    return Path.GetFileName(decoded);
            }
            catch
            {
                // Fall through to filename=
            }
        }

        // Standard ContentDispositionHeaderValue parse
        if (ContentDispositionHeaderValue.TryParse(header, out var cd))
        {
            var candidate = cd.FileNameStar ?? cd.FileName;
            if (!string.IsNullOrWhiteSpace(candidate))
                return Path.GetFileName(candidate.Trim().Trim('"'));
        }

        // Fallback regex for slightly malformed headers
        var plainMatch = FilenamePlainRegex().Match(header);
        if (plainMatch.Success)
        {
            var val = plainMatch.Groups[1].Value.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(val))
                return Path.GetFileName(val);
        }

        return null;
    }

    public static string ExtractFromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return string.Empty;

        var rawPath = uri.AbsolutePath;
        if (string.IsNullOrEmpty(rawPath) || rawPath == "/") return string.Empty;

        var lastSegment = rawPath.TrimEnd('/').Split('/').LastOrDefault();
        if (string.IsNullOrWhiteSpace(lastSegment)) return string.Empty;

        try
        {
            return Uri.UnescapeDataString(lastSegment);
        }
        catch
        {
            return lastSegment;
        }
    }

    public static string Sanitize(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return "download";

        // Remove directory traversal segments
        fileName = fileName.Replace('\\', '/');
        var idx = fileName.LastIndexOf('/');
        if (idx >= 0) fileName = fileName[(idx + 1)..];

        var invalid = Path.GetInvalidFileNameChars();
        var chars = fileName.Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray();
        var clean = new string(chars).Trim().TrimEnd('.');

        // Collapse repeated spaces/underscores gently
        clean = MultiSpaceRegex().Replace(clean, " ");

        if (string.IsNullOrWhiteSpace(clean)) return "download";

        // Guard against Windows reserved device names (e.g., CON.txt, NUL)
        var nameWithoutExt = Path.GetFileNameWithoutExtension(clean);
        var ext = Path.GetExtension(clean);
        if (ReservedWindowsNames.Contains(nameWithoutExt))
            clean = $"_{nameWithoutExt}{ext}";

        // Cap length reasonably for MAX_PATH safety
        if (clean.Length > 180)
        {
            var maxBase = Math.Max(1, 180 - ext.Length);
            clean = clean[..maxBase].TrimEnd('.', ' ') + ext;
        }

        return clean;
    }

    public static string GetExtensionForMime(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return string.Empty;
        var mime = contentType.Split(';')[0].Trim();
        return MimeExtensions.TryGetValue(mime, out var ext) ? ext : string.Empty;
    }

    public static string EnsureExtension(string fileName, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(Path.GetExtension(fileName)))
            return fileName;
        var ext = GetExtensionForMime(contentType);
        return string.IsNullOrEmpty(ext) ? fileName : fileName + ext;
    }

    public static string DeduplicatePath(string directory, string fileName)
    {
        var safeName = Sanitize(fileName);
        var target = Path.Combine(directory, safeName);
        if (!File.Exists(target) && !File.Exists($"{target}.luka.part"))
            return safeName;

        var stem = Path.GetFileNameWithoutExtension(safeName);
        var ext = Path.GetExtension(safeName);
        for (var i = 1; i <= 9999; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            var candidatePath = Path.Combine(directory, candidate);
            if (!File.Exists(candidatePath) && !File.Exists($"{candidatePath}.luka.part"))
                return candidate;
        }

        return $"{stem}_{Guid.NewGuid():N}{ext}";
    }

    public static CategoryRule? MatchCategory(string fileNameOrUrl, IEnumerable<CategoryRule> rules)
    {
        var ext = string.Empty;
        if (Uri.TryCreate(fileNameOrUrl, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase))
                return rules.FirstOrDefault(r => r.Name.Equals("Torrents", StringComparison.OrdinalIgnoreCase));
            ext = Path.GetExtension(uri.AbsolutePath);
        }
        else
        {
            ext = Path.GetExtension(fileNameOrUrl);
        }

        if (string.IsNullOrWhiteSpace(ext)) return null;

        return rules.FirstOrDefault(r => r.Extensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)));
    }

    public static List<string> ParseExtensions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var token in raw.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var ext = token.Trim().Trim('*').ToLowerInvariant();
            if (ext.Length == 0) continue;
            if (!ext.StartsWith('.')) ext = "." + ext;
            if (ext.Length < 2 || ext.Length > 20) continue;
            if (ext.Skip(1).Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '_' or '.'))) continue;
            if (seen.Add(ext)) result.Add(ext);
        }
        return result;
    }

    public static string ResolveCategoryName(string fileNameOrUrl, IEnumerable<CategoryRule> rules)
        => MatchCategory(fileNameOrUrl, rules)?.Name ?? "Other";

    [GeneratedRegex(@"filename\*\s*=\s*(?:[^']*'[^']*')([^;\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FilenameStarRegex();

    [GeneratedRegex(@"filename\s*=\s*""?([^"";\r\n]+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex FilenamePlainRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();
}
