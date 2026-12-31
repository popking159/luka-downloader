using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class HlsVariant
{
    public string Url { get; set; } = string.Empty;
    public int Bandwidth { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class HlsKeyInfo
{
    public string Method { get; set; } = "NONE";
    public string? KeyUrl { get; set; }
    public byte[]? Iv { get; set; }
}

public sealed class HlsSegmentInfo
{
    public int SequenceNumber { get; set; }
    public string Url { get; set; } = string.Empty;
    public double Duration { get; set; }
    public HlsKeyInfo? Key { get; set; }
}

public sealed class HlsPlaylist
{
    public bool IsMaster { get; set; }
    public List<HlsVariant> Variants { get; set; } = [];
    public string? InitMapUrl { get; set; }
    public List<HlsSegmentInfo> Segments { get; set; } = [];
}

public sealed partial class HlsDownloader
{
    public static HlsPlaylist ParsePlaylist(string content, string baseUrl)
    {
        var baseUri = new Uri(baseUrl);
        var playlist = new HlsPlaylist();
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .ToList();

        if (lines.Any(l => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase)))
        {
            playlist.IsMaster = true;
            for (var i = 0; i < lines.Count; i++)
            {
                if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase)) continue;
                var info = lines[i];
                var variant = new HlsVariant();
                var bwMatch = BandwidthRegex().Match(info);
                if (bwMatch.Success && int.TryParse(bwMatch.Groups[1].Value, out var bw))
                    variant.Bandwidth = bw;
                var resMatch = ResolutionRegex().Match(info);
                if (resMatch.Success)
                {
                    variant.Resolution = $"{resMatch.Groups[1].Value}x{resMatch.Groups[2].Value}";
                    int.TryParse(resMatch.Groups[1].Value, out var w);
                    int.TryParse(resMatch.Groups[2].Value, out var h);
                    variant.Width = w;
                    variant.Height = h;
                }

                // Next non-comment line is URI
                for (var j = i + 1; j < lines.Count; j++)
                {
                    if (!lines[j].StartsWith('#'))
                    {
                        variant.Url = new Uri(baseUri, lines[j]).ToString();
                        playlist.Variants.Add(variant);
                        i = j;
                        break;
                    }
                }
            }
            return playlist;
        }

        // Media playlist
        var mediaSeq = 0;
        var currentKey = new HlsKeyInfo { Method = "NONE" };
        double pendingDuration = 0;

        foreach (var line in lines)
        {
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.OrdinalIgnoreCase))
            {
                var val = line["#EXT-X-MEDIA-SEQUENCE:".Length..].Trim();
                int.TryParse(val, out mediaSeq);
            }
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase))
            {
                var attrs = line["#EXT-X-KEY:".Length..];
                var methodMatch = MethodRegex().Match(attrs);
                var method = methodMatch.Success ? methodMatch.Groups[1].Value.Trim() : "NONE";
                var keyInfo = new HlsKeyInfo { Method = method };

                if (method.Equals("AES-128", StringComparison.OrdinalIgnoreCase))
                {
                    var uriMatch = UriAttrRegex().Match(attrs);
                    if (uriMatch.Success)
                        keyInfo.KeyUrl = new Uri(baseUri, uriMatch.Groups[1].Value).ToString();

                    var ivMatch = IvRegex().Match(attrs);
                    if (ivMatch.Success)
                    {
                        var hex = ivMatch.Groups[1].Value.Trim();
                        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
                        keyInfo.Iv = Convert.FromHexString(hex.PadLeft(32, '0'));
                    }
                }
                currentKey = keyInfo;
            }
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
            {
                var uriMatch = UriAttrRegex().Match(line);
                if (uriMatch.Success)
                    playlist.InitMapUrl = new Uri(baseUri, uriMatch.Groups[1].Value).ToString();
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var durStr = line["#EXTINF:".Length..].Split(',')[0].Trim();
                double.TryParse(durStr, NumberStyles.Any, CultureInfo.InvariantCulture, out pendingDuration);
            }
            else if (!line.StartsWith('#'))
            {
                playlist.Segments.Add(new HlsSegmentInfo
                {
                    SequenceNumber = mediaSeq++,
                    Duration = pendingDuration,
                    Url = new Uri(baseUri, line).ToString(),
                    Key = currentKey.Method.Equals("NONE", StringComparison.OrdinalIgnoreCase) ? null : currentKey
                });
                pendingDuration = 0;
            }
        }

        return playlist;
    }

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        string? ffmpegPath,
        SpeedLimiter? globalLimiter,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 10, 180)));
        var itemLimiter = new SpeedLimiter(item.PerDownloadSpeedLimitBytes);

        item.Status = DownloadStatus.Probing;
        item.ErrorMessage = null;
        onProgress?.Invoke(item);

        var playlistUrl = item.EffectiveUrl;
        var text = await GetStringAsync(client, playlistUrl, item, ct).ConfigureAwait(false);
        var playlist = ParsePlaylist(text, playlistUrl);

        if (playlist.IsMaster)
        {
            if (playlist.Variants.Count == 0)
                throw new InvalidDataException("HLS master playlist contains no playable variants.");

            HlsVariant selected;
            if (item.HlsSelectedBandwidth.HasValue)
            {
                selected = playlist.Variants
                    .OrderBy(v => Math.Abs(v.Bandwidth - item.HlsSelectedBandwidth.Value))
                    .First();
            }
            else
            {
                selected = playlist.Variants.OrderByDescending(v => v.Bandwidth).First();
            }

            playlistUrl = selected.Url;
            text = await GetStringAsync(client, playlistUrl, item, ct).ConfigureAwait(false);
            playlist = ParsePlaylist(text, playlistUrl);
        }

        if (playlist.Segments.Count == 0)
            throw new InvalidDataException("HLS media playlist contains no segments.");

        Directory.CreateDirectory(item.SaveDirectory);
        if (string.IsNullOrWhiteSpace(item.FileName))
        {
            var baseName = Path.GetFileNameWithoutExtension(FilenameResolver.ExtractFromUrl(item.Url));
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "stream";
            var ext = !string.IsNullOrWhiteSpace(ffmpegPath) && File.Exists(ffmpegPath) ? ".mp4" : ".ts";
            item.FileName = FilenameResolver.DeduplicatePath(item.SaveDirectory, baseName + ext);
        }

        item.Category = "Videos";
        item.HlsTotalSegments = playlist.Segments.Count;
        item.Status = DownloadStatus.Downloading;
        item.SupportsResume = true;

        var tempDir = Path.Combine(item.SaveDirectory, $".luka_hls_{item.Id}");
        Directory.CreateDirectory(tempDir);

        // Cache AES keys by URL
        var keyCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var keyLock = new SemaphoreSlim(1, 1);

        async Task<byte[]> GetKeyBytesAsync(string keyUrl)
        {
            await keyLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (keyCache.TryGetValue(keyUrl, out var cached)) return cached;
                var bytes = await GetBytesAsync(client, keyUrl, item, ct).ConfigureAwait(false);
                keyCache[keyUrl] = bytes;
                return bytes;
            }
            finally
            {
                keyLock.Release();
            }
        }

        // Download init map segment if present (fMP4 HLS)
        string? initMapPath = null;
        if (!string.IsNullOrWhiteSpace(playlist.InitMapUrl))
        {
            initMapPath = Path.Combine(tempDir, "init.mp4");
            if (!File.Exists(initMapPath))
            {
                var initBytes = await GetBytesAsync(client, playlist.InitMapUrl, item, ct).ConfigureAwait(false);
                await File.WriteAllBytesAsync(initMapPath, initBytes, ct).ConfigureAwait(false);
            }
        }

        var completedCount = 0;
        long totalBytesDownloaded = 0;
        var lastTick = Environment.TickCount64;
        long lastBytes = 0;
        var concurrency = Math.Clamp(item.ConnectionCount, 1, 16);

        await Parallel.ForEachAsync(
            playlist.Segments,
            new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct },
            async (seg, token) =>
            {
                var segPath = Path.Combine(tempDir, $"seg_{seg.SequenceNumber:D6}.ts");
                if (File.Exists(segPath) && new FileInfo(segPath).Length > 0)
                {
                    var len = new FileInfo(segPath).Length;
                    Interlocked.Add(ref totalBytesDownloaded, len);
                    item.HlsCompletedSegments = Interlocked.Increment(ref completedCount);
                    item.DownloadedBytes = Interlocked.Read(ref totalBytesDownloaded);
                    return;
                }

                var data = await GetBytesAsync(client, seg.Url, item, token).ConfigureAwait(false);

                itemLimiter.BytesPerSecond = item.PerDownloadSpeedLimitBytes;
                await SpeedLimiter.ThrottleDualAsync(data.Length, globalLimiter, itemLimiter, token).ConfigureAwait(false);

                if (seg.Key is not null && seg.Key.Method.Equals("AES-128", StringComparison.OrdinalIgnoreCase) && seg.Key.KeyUrl is not null)
                {
                    var keyBytes = await GetKeyBytesAsync(seg.Key.KeyUrl).ConfigureAwait(false);
                    var iv = seg.Key.Iv ?? BuildSequenceIv(seg.SequenceNumber);
                    data = DecryptAes128Cbc(data, keyBytes, iv);
                }

                var tmpSeg = segPath + ".tmp";
                await File.WriteAllBytesAsync(tmpSeg, data, token).ConfigureAwait(false);
                File.Move(tmpSeg, segPath, overwrite: true);

                var bytesNow = Interlocked.Add(ref totalBytesDownloaded, data.Length);
                var doneNow = Interlocked.Increment(ref completedCount);
                item.HlsCompletedSegments = doneNow;
                item.DownloadedBytes = bytesNow;

                var now = Environment.TickCount64;
                var dt = (now - Interlocked.Read(ref lastTick)) / 1000.0;
                if (dt >= 0.25)
                {
                    Interlocked.Exchange(ref lastTick, now);
                    var prev = Interlocked.Exchange(ref lastBytes, bytesNow);
                    var speed = Math.Max(0, bytesNow - prev) / Math.Max(0.05, dt);
                    item.SpeedBytesPerSec = speed;
                    onProgress?.Invoke(item);
                }
            }).ConfigureAwait(false);

        // Merge segments
        item.Status = DownloadStatus.Merging;
        item.SpeedBytesPerSec = 0;
        onProgress?.Invoke(item);

        var rawMerged = Path.Combine(tempDir, "merged.ts");
        await using (var outFs = new FileStream(rawMerged, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
        {
            if (initMapPath is not null && File.Exists(initMapPath))
            {
                await using var initFs = File.OpenRead(initMapPath);
                await initFs.CopyToAsync(outFs, ct).ConfigureAwait(false);
            }

            foreach (var seg in playlist.Segments)
            {
                var segPath = Path.Combine(tempDir, $"seg_{seg.SequenceNumber:D6}.ts");
                await using var segFs = File.OpenRead(segPath);
                await segFs.CopyToAsync(outFs, ct).ConfigureAwait(false);
            }
        }

        // Remux to MP4 via FFmpeg if target ends with .mp4 and ffmpeg is available
        if (item.FullPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(ffmpegPath)
            && File.Exists(ffmpegPath))
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-y -i \"{rawMerged}\" -c copy -bsf:a aac_adtstoasc \"{item.FullPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FFmpeg.");
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                // Fallback to raw merged copy if remuxing fails
                File.Move(rawMerged, item.FullPath, overwrite: true);
            }
        }
        else
        {
            File.Move(rawMerged, item.FullPath, overwrite: true);
        }

        try { Directory.Delete(tempDir, recursive: true); } catch { /* best-effort cleanup */ }

        var finalLen = File.Exists(item.FullPath) ? new FileInfo(item.FullPath).Length : item.DownloadedBytes;
        item.DownloadedBytes = finalLen;
        item.TotalBytes = finalLen;
        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTimeOffset.UtcNow;
        item.EtaSeconds = 0;
        onProgress?.Invoke(item);
    }

    public static byte[] DecryptAes128Cbc(byte[] cipherText, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipherText, 0, cipherText.Length);
    }

    public static byte[] BuildSequenceIv(int sequenceNumber)
    {
        var iv = new byte[16];
        var seqBytes = BitConverter.GetBytes((ulong)sequenceNumber);
        if (BitConverter.IsLittleEndian) Array.Reverse(seqBytes);
        Buffer.BlockCopy(seqBytes, 0, iv, 8, 8);
        return iv;
    }

    private static async Task<string> GetStringAsync(HttpClient client, string url, DownloadItem item, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        HttpClientFactory.ApplyHeaders(req, item);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> GetBytesAsync(HttpClient client, string url, DownloadItem item, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        HttpClientFactory.ApplyHeaders(req, item);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    [GeneratedRegex(@"BANDWIDTH=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex BandwidthRegex();

    [GeneratedRegex(@"RESOLUTION=(\d+)x(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ResolutionRegex();

    [GeneratedRegex(@"METHOD=([^,\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MethodRegex();

    [GeneratedRegex(@"URI=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex UriAttrRegex();

    [GeneratedRegex(@"IV=(0x[0-9a-fA-F]+|[0-9a-fA-F]+)", RegexOptions.IgnoreCase)]
    private static partial Regex IvRegex();
}
