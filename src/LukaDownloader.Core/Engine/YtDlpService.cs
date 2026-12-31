using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed partial class YtDlpService
{
    private readonly ToolsUpdater _tools;

    public YtDlpService(ToolsUpdater tools)
    {
        _tools = tools;
    }

    public async Task<MediaInfo> ProbeAsync(
        string url,
        AppSettings settings,
        string? cookies = null,
        CancellationToken ct = default)
    {
        var ytDlpPath = await _tools.EnsureYtDlpAsync(settings, ct: ct).ConfigureAwait(false);
        var denoPath = await _tools.EnsureDenoAsync(settings, ct: ct).ConfigureAwait(false);

        var args = new StringBuilder();
        args.Append("--no-warnings --dump-single-json --flat-playlist ");
        args.Append($"--js-runtimes \"deno:{denoPath}\" ");
        AppendProxyAndCookies(args, settings, cookies);
        args.Append('"').Append(url).Append('"');

        var psi = CreateToolStartInfo(ytDlpPath, args.ToString(), _tools.ToolsDirectory);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start yt-dlp.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"yt-dlp probe failed: {stderr.Trim()}");

        return ParseProbeJson(stdout, url);
    }

    public static MediaInfo ParseProbeJson(string json, string fallbackUrl)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var info = new MediaInfo
        {
            Url = fallbackUrl,
            Title = root.TryGetProperty("title", out var t) ? t.GetString() ?? fallbackUrl : fallbackUrl,
            Uploader = root.TryGetProperty("uploader", out var u) ? u.GetString() : null,
            ThumbnailUrl = root.TryGetProperty("thumbnail", out var th) ? th.GetString() : null,
            DurationSeconds = root.TryGetProperty("duration", out var dur) && dur.ValueKind == JsonValueKind.Number ? dur.GetDouble() : null
        };

        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            info.IsPlaylist = true;
            var idx = 1;
            foreach (var entry in entries.EnumerateArray())
            {
                var entryUrl = entry.TryGetProperty("url", out var eu) ? eu.GetString() : null;
                if (string.IsNullOrWhiteSpace(entryUrl) && entry.TryGetProperty("webpage_url", out var wu))
                    entryUrl = wu.GetString();
                if (string.IsNullOrWhiteSpace(entryUrl)) continue;

                info.PlaylistEntries.Add(new PlaylistEntryInfo
                {
                    Index = idx++,
                    Title = entry.TryGetProperty("title", out var et) ? et.GetString() ?? $"Item {idx}" : $"Item {idx}",
                    Url = entryUrl,
                    DurationSeconds = entry.TryGetProperty("duration", out var ed) && ed.ValueKind == JsonValueKind.Number ? ed.GetDouble() : null,
                    IsSelected = true
                });
            }
            return info;
        }

        if (root.TryGetProperty("subtitles", out var subs) && subs.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in subs.EnumerateObject())
                info.SubtitleLanguages.Add(prop.Name);
        }

        if (root.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in formats.EnumerateArray())
            {
                var id = f.TryGetProperty("format_id", out var fi) ? fi.GetString() ?? "" : "";
                var ext = f.TryGetProperty("ext", out var fe) ? fe.GetString() ?? "" : "";
                var vcodec = f.TryGetProperty("vcodec", out var vc) ? vc.GetString() : null;
                var acodec = f.TryGetProperty("acodec", out var ac) ? ac.GetString() : null;
                var hasVideo = !string.IsNullOrEmpty(vcodec) && vcodec != "none";
                var hasAudio = !string.IsNullOrEmpty(acodec) && acodec != "none";
                if (!hasVideo && !hasAudio) continue;

                int? height = f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : null;
                int? width = f.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : null;
                double? fps = f.TryGetProperty("fps", out var fp) && fp.ValueKind == JsonValueKind.Number ? fp.GetDouble() : null;
                long? size = null;
                if (f.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number) size = fs.GetInt64();
                else if (f.TryGetProperty("filesize_approx", out var fsa) && fsa.ValueKind == JsonValueKind.Number) size = fsa.GetInt64();
                double? tbr = f.TryGetProperty("tbr", out var tb) && tb.ValueKind == JsonValueKind.Number ? tb.GetDouble() : null;

                var res = hasVideo && height.HasValue ? $"{height}p" : (hasAudio ? "Audio" : "Stream");
                var sizeText = size.HasValue ? $" · {FormatUtils.FormatBytes(size.Value)}" : "";
                var fpsText = fps.HasValue && fps > 30 ? $" {fps:0}fps" : "";
                var kind = hasVideo && hasAudio ? "A+V" : (hasVideo ? "Video" : "Audio");

                info.Formats.Add(new MediaFormatInfo
                {
                    FormatId = id,
                    Extension = ext,
                    Resolution = res,
                    Height = height,
                    Width = width,
                    Fps = fps,
                    FileSizeBytes = size,
                    VideoCodec = vcodec,
                    AudioCodec = acodec,
                    BitrateKbps = tbr,
                    HasVideo = hasVideo,
                    HasAudio = hasAudio,
                    DisplayLabel = $"{res}{fpsText} [{ext}] ({kind}){sizeText}"
                });
            }

            info.Formats = info.Formats
                .OrderByDescending(x => x.HasVideo)
                .ThenByDescending(x => x.Height ?? 0)
                .ThenByDescending(x => x.BitrateKbps ?? 0)
                .ToList();
        }

        return info;
    }

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        item.Status = DownloadStatus.Probing;
        item.ErrorMessage = "Preparing yt-dlp / Deno / FFmpeg...";
        item.ActiveConnections = 0;
        onProgress?.Invoke(item);

        var prepProgress = new Progress<string>(msg =>
        {
            item.ErrorMessage = msg;
            onProgress?.Invoke(item);
        });

        var ytDlpPath = await _tools.EnsureYtDlpAsync(settings, prepProgress, ct).ConfigureAwait(false);
        var denoPath = await _tools.EnsureDenoAsync(settings, prepProgress, ct).ConfigureAwait(false);
        var ffmpegPath = await _tools.EnsureFfmpegAsync(settings, prepProgress, ct).ConfigureAwait(false);

        Directory.CreateDirectory(item.SaveDirectory);
        item.Status = DownloadStatus.Downloading;
        item.ErrorMessage = null;
        item.ActiveConnections = 1;
        onProgress?.Invoke(item);

        var args = new StringBuilder();
        args.Append("--newline --no-color --no-playlist ");
        args.Append($"--js-runtimes \"deno:{denoPath}\" ");
        args.Append($"--ffmpeg-location \"{_tools.ToolsDirectory}\" ");

        if (item.AudioOnly)
        {
            var audioFmt = string.IsNullOrWhiteSpace(item.AudioFormat) ? "mp3" : item.AudioFormat;
            args.Append($"-x --audio-format {audioFmt} --audio-quality 0 ");
        }
        else if (!string.IsNullOrWhiteSpace(item.VideoFormatId))
        {
            var fmt = !item.VideoFormatId.Contains('+')
                ? $"{item.VideoFormatId}+bestaudio/{item.VideoFormatId}/best"
                : item.VideoFormatId;
            args.Append($"-f \"{fmt}\" ");
            args.Append("--merge-output-format mp4 ");
        }
        else
        {
            args.Append("-f \"bv*+ba/b\" --merge-output-format mp4 ");
        }

        if (!string.IsNullOrWhiteSpace(item.ClipStart) || !string.IsNullOrWhiteSpace(item.ClipEnd))
        {
            var start = string.IsNullOrWhiteSpace(item.ClipStart) ? "0:00" : item.ClipStart.Trim();
            var end = string.IsNullOrWhiteSpace(item.ClipEnd) ? "inf" : item.ClipEnd.Trim();
            args.Append($"--download-sections \"*{start}-{end}\" ");
        }

        if (item.EmbedSubtitles && !string.IsNullOrWhiteSpace(item.SubtitleLangs))
            args.Append($"--write-subs --embed-subs --sub-langs \"{item.SubtitleLangs}\" ");

        if (item.EmbedThumbnail && File.Exists(ffmpegPath))
            args.Append("--embed-thumbnail ");

        if (item.PerDownloadSpeedLimitBytes > 0)
            args.Append($"--limit-rate {item.PerDownloadSpeedLimitBytes} ");
        else if (settings.GlobalSpeedLimitEnabled && settings.GlobalSpeedLimitBytes > 0)
            args.Append($"--limit-rate {settings.GlobalSpeedLimitBytes} ");

        if (!string.IsNullOrWhiteSpace(item.Referer))
            args.Append($"--referer \"{item.Referer}\" ");

        if (!string.IsNullOrWhiteSpace(item.UserAgent))
            args.Append($"--user-agent \"{item.UserAgent}\" ");

        AppendProxyAndCookies(args, settings, item.Cookies);

        var outputTemplate = string.IsNullOrWhiteSpace(item.FileName)
            ? Path.Combine(item.SaveDirectory, "%(title)s.%(ext)s")
            : Path.Combine(item.SaveDirectory, item.FileName);

        args.Append($"-o \"{outputTemplate}\" ");
        args.Append($"\"{item.EffectiveUrl}\"");

        var psi = CreateToolStartInfo(ytDlpPath, args.ToString(), _tools.ToolsDirectory);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start yt-dlp.");
        var errSb = new StringBuilder();
        string? finalOutputPath = null;

        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
        });

        var errTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (errSb.Length < 4000) errSb.AppendLine(line);
            }
        }, ct);

        while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            var discoveredPath = ParseProgressLine(line, item);
            if (!string.IsNullOrWhiteSpace(discoveredPath))
                finalOutputPath = discoveredPath;
            onProgress?.Invoke(item);
        }

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        try { await errTask.ConfigureAwait(false); } catch { /* ignore */ }

        item.ActiveConnections = 0;
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"yt-dlp failed (exit {proc.ExitCode}): {errSb.ToString().Trim()}");

        if (!string.IsNullOrWhiteSpace(finalOutputPath))
        {
            item.FileName = Path.GetFileName(finalOutputPath);
        }

        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTimeOffset.UtcNow;
        item.SpeedBytesPerSec = 0;
        item.EtaSeconds = 0;
        item.ErrorMessage = null;

        var checkPath = !string.IsNullOrWhiteSpace(finalOutputPath) && File.Exists(finalOutputPath)
            ? finalOutputPath
            : item.FullPath;
        if (File.Exists(checkPath))
        {
            var len = new FileInfo(checkPath).Length;
            item.TotalBytes = len;
            item.DownloadedBytes = len;
        }
        onProgress?.Invoke(item);
    }

    private static ProcessStartInfo CreateToolStartInfo(string fileName, string arguments, string toolsDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        psi.Environment["PATH"] = $"{toolsDir}{Path.PathSeparator}{currentPath}";
        return psi;
    }

    private static string? ParseProgressLine(string line, DownloadItem item)
    {
        var mergeMatch = MergerRegex().Match(line);
        if (mergeMatch.Success)
        {
            item.Status = DownloadStatus.Merging;
            var mergedPath = mergeMatch.Groups[1].Value.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(mergedPath))
            {
                item.FileName = Path.GetFileName(mergedPath);
                return mergedPath;
            }
            return null;
        }

        var extractMatch = ExtractAudioRegex().Match(line);
        if (extractMatch.Success)
        {
            item.Status = DownloadStatus.Merging;
            var outPath = extractMatch.Groups[1].Value.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(outPath))
            {
                item.FileName = Path.GetFileName(outPath);
                return outPath;
            }
            return null;
        }

        var destMatch = DestinationRegex().Match(line);
        if (destMatch.Success)
        {
            var destPath = destMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(destPath))
            {
                item.FileName = Path.GetFileName(destPath);
                return destPath;
            }
            return null;
        }

        var progMatch = ProgressRegex().Match(line);
        if (!progMatch.Success) return null;

        if (double.TryParse(progMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var pct)
            && TryParseSize(progMatch.Groups[2].Value, progMatch.Groups[3].Value, out var total))
        {
            item.TotalBytes = total;
            item.DownloadedBytes = (long)(total * (pct / 100.0));
        }

        if (TryParseSize(progMatch.Groups[4].Value, progMatch.Groups[5].Value, out var speed))
            item.SpeedBytesPerSec = speed;

        var etaStr = progMatch.Groups[6].Value;
        if (!string.IsNullOrWhiteSpace(etaStr) && TimeSpan.TryParse(etaStr.Length == 5 ? "00:" + etaStr : etaStr, out var eta))
            item.EtaSeconds = eta.TotalSeconds;

        return null;
    }

    private static bool TryParseSize(string valueStr, string unitStr, out long bytes)
    {
        bytes = 0;
        if (!double.TryParse(valueStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
            return false;
        double mul = unitStr.ToUpperInvariant() switch
        {
            "B" => 1,
            "KIB" => 1024,
            "KB" => 1000,
            "MIB" => 1024 * 1024,
            "MB" => 1000 * 1000,
            "GIB" => 1024d * 1024 * 1024,
            "GB" => 1000d * 1000 * 1000,
            _ => 1
        };
        bytes = (long)(val * mul);
        return true;
    }

    private static void AppendProxyAndCookies(StringBuilder args, AppSettings settings, string? cookies)
    {
        if (settings.ProxyEnabled && !string.IsNullOrWhiteSpace(settings.ProxyHost))
        {
            var scheme = settings.ProxyType == ProxyType.Socks5 ? "socks5" : "http";
            var auth = !string.IsNullOrEmpty(settings.ProxyUsername)
                ? $"{Uri.EscapeDataString(settings.ProxyUsername)}:{Uri.EscapeDataString(settings.ProxyPassword ?? "")}@"
                : "";
            args.Append($"--proxy \"{scheme}://{auth}{settings.ProxyHost}:{settings.ProxyPort}\" ");
        }
        if (!string.IsNullOrWhiteSpace(cookies))
        {
            args.Append($"--add-header \"Cookie: {cookies.Replace("\"", "\\\"")}\" ");
        }
    }

    [GeneratedRegex(@"\[download\]\s+(\d+(?:\.\d+)?)%\s+of\s+~?(\d+(?:\.\d+)?)([KMG]?i?B)\s+at\s+(\d+(?:\.\d+)?)([KMG]?i?B)/s(?:\s+ETA\s+(\d+:\d+(?::\d+)?))?", RegexOptions.IgnoreCase)]
    private static partial Regex ProgressRegex();

    [GeneratedRegex(@"\[download\]\s+Destination:\s+(.+)", RegexOptions.IgnoreCase)]
    private static partial Regex DestinationRegex();

    [GeneratedRegex(@"\[ExtractAudio\]\s+Destination:\s+(.+)", RegexOptions.IgnoreCase)]
    private static partial Regex ExtractAudioRegex();

    [GeneratedRegex(@"\[Merger\]\s+Merging formats into\s+""?(.+?)""?$", RegexOptions.IgnoreCase)]
    private static partial Regex MergerRegex();
}
