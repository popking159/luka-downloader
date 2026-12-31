using System.Net;
using System.Net.Http.Headers;
using LukaDownloader.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace LukaDownloader.Core.Engine;

public sealed class ProbeResult
{
    public string FinalUrl { get; set; } = string.Empty;
    public long ContentLength { get; set; } = -1;
    public bool SupportsRanges { get; set; }
    public string? ContentDisposition { get; set; }
    public string? ContentType { get; set; }
    public string SuggestedFileName { get; set; } = string.Empty;
}

public sealed class SegmentedHttpDownloader
{
    private const long MinSegmentSize = 256 * 1024;       // 256 KB minimum initial split
    private const long MinStealRemaining = 512 * 1024;    // 512 KB remaining before work-stealing splits
    private const int BufferSize = 64 * 1024;

    public async Task<ProbeResult> ProbeAsync(
        HttpClient client,
        DownloadItem item,
        CancellationToken ct)
    {
        var url = item.EffectiveUrl;
        HttpResponseMessage? response = null;

        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, url);
            HttpClientFactory.ApplyHeaders(headReq, item);
            response = await client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.Forbidden or HttpStatusCode.NotImplemented)
            {
                response.Dispose();
                response = null;
            }
        }
        catch (HttpRequestException)
        {
            response?.Dispose();
            response = null;
        }

        if (response is null)
        {
            using var rangeReq = new HttpRequestMessage(HttpMethod.Get, url);
            HttpClientFactory.ApplyHeaders(rangeReq, item);
            rangeReq.Headers.Range = new RangeHeaderValue(0, 0);
            response = await client.SendAsync(rangeReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }

        using (response)
        {
            response.EnsureSuccessStatusCode();

            var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? url;
            long contentLength = -1;
            var supportsRanges = false;

            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                supportsRanges = true;
                if (response.Content.Headers.ContentRange?.Length is long fullLen)
                    contentLength = fullLen;
            }
            else
            {
                contentLength = response.Content.Headers.ContentLength ?? -1;
                if (response.Headers.AcceptRanges.Any(v => v.Equals("bytes", StringComparison.OrdinalIgnoreCase)))
                    supportsRanges = true;
            }

            string? cd = null;
            if (response.Content.Headers.TryGetValues("Content-Disposition", out var cdVals))
                cd = string.Join("; ", cdVals);
            var ctHeader = response.Content.Headers.ContentType?.MediaType;

            return new ProbeResult
            {
                FinalUrl = finalUrl,
                ContentLength = contentLength,
                SupportsRanges = supportsRanges && contentLength > 0,
                ContentDisposition = cd,
                ContentType = ctHeader,
                SuggestedFileName = FilenameResolver.Resolve(finalUrl, cd, ctHeader)
            };
        }
    }

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        SpeedLimiter? globalLimiter,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        var timeoutSec = Math.Clamp(settings.TimeoutSeconds, 5, 300);
        using var client = HttpClientFactory.Create(settings, Timeout.InfiniteTimeSpan);
        var itemLimiter = new SpeedLimiter(item.PerDownloadSpeedLimitBytes);

        // Step 1: Probe unless we already have valid persisted segments & part file.
        var canResumeExisting = item.SupportsResume
            && item.TotalBytes > 0
            && item.Segments.Count > 0
            && File.Exists(item.TempPath);

        if (!canResumeExisting)
        {
            item.Status = DownloadStatus.Probing;
            item.ErrorMessage = null;
            onProgress?.Invoke(item);

            ProbeResult probe;
            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                probe = await ProbeAsync(client, item, probeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out connecting to {item.EffectiveUrl}");
            }

            item.FinalUrl = probe.FinalUrl;
            item.TotalBytes = probe.ContentLength;
            item.SupportsResume = probe.SupportsRanges;

            if (string.IsNullOrWhiteSpace(item.FileName))
            {
                Directory.CreateDirectory(item.SaveDirectory);
                item.FileName = FilenameResolver.DeduplicatePath(item.SaveDirectory, probe.SuggestedFileName);
            }
            else if (item.DownloadedBytes == 0 && File.Exists(item.FullPath))
            {
                Directory.CreateDirectory(item.SaveDirectory);
                item.FileName = FilenameResolver.DeduplicatePath(item.SaveDirectory, item.FileName);
            }

            item.Category = FilenameResolver.ResolveCategoryName(item.FileName, settings.Categories);
            item.Segments = BuildInitialSegments(item.TotalBytes, item.SupportsResume, Math.Clamp(item.ConnectionCount, 1, 32));
            item.DownloadedBytes = 0;
        }
        else
        {
            // Recalculate downloaded bytes from persisted segments
            item.DownloadedBytes = item.Segments.Sum(s => s.Downloaded);
            item.ErrorMessage = null;
        }

        Directory.CreateDirectory(item.SaveDirectory);
        item.Status = DownloadStatus.Downloading;
        onProgress?.Invoke(item);

        // Live progress & speed sampler
        long lastSampleBytes = item.DownloadedBytes;
        long lastSampleTick = Environment.TickCount64;
        using var progressCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progressTask = Task.Run(async () =>
        {
            while (!progressCts.Token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(250, progressCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // Keep per-download limiter synced with live UI changes
                itemLimiter.BytesPerSecond = item.PerDownloadSpeedLimitBytes;

                var now = Environment.TickCount64;
                var dt = Math.Max(0.05, (now - lastSampleTick) / 1000.0);
                var currentBytes = item.Segments.Count > 0 ? item.Segments.Sum(s => s.Downloaded) : item.DownloadedBytes;
                var delta = Math.Max(0, currentBytes - lastSampleBytes);
                lastSampleBytes = currentBytes;
                lastSampleTick = now;

                var instantSpeed = delta / dt;
                item.SpeedBytesPerSec = item.SpeedBytesPerSec <= 0
                    ? instantSpeed
                    : item.SpeedBytesPerSec * 0.65 + instantSpeed * 0.35;
                item.DownloadedBytes = currentBytes;

                if (item.TotalBytes > 0 && item.SpeedBytesPerSec > 1)
                    item.EtaSeconds = Math.Max(0, (item.TotalBytes - currentBytes) / item.SpeedBytesPerSec);
                else
                    item.EtaSeconds = -1;

                onProgress?.Invoke(item);
            }
        }, progressCts.Token);

        try
        {
            if (item.SupportsResume && item.TotalBytes > 0)
            {
                await DownloadSegmentedAsync(client, item, settings, timeoutSec, globalLimiter, itemLimiter, ct).ConfigureAwait(false);
            }
            else
            {
                await DownloadSingleStreamAsync(client, item, settings, timeoutSec, globalLimiter, itemLimiter, ct).ConfigureAwait(false);
            }

            // Verify all bytes written before final rename
            if (item.TotalBytes > 0)
            {
                item.DownloadedBytes = item.TotalBytes;
                foreach (var seg in item.Segments)
                {
                    seg.Downloaded = seg.TotalLength;
                    seg.IsCompleted = true;
                }
            }

            if (File.Exists(item.TempPath))
            {
                if (File.Exists(item.FullPath))
                    File.Delete(item.FullPath);
                File.Move(item.TempPath, item.FullPath, overwrite: true);
            }

            item.Status = DownloadStatus.Completed;
            item.CompletedAt = DateTimeOffset.UtcNow;
            item.SpeedBytesPerSec = 0;
            item.EtaSeconds = 0;
            item.ActiveConnections = 0;
        }
        finally
        {
            await progressCts.CancelAsync().ConfigureAwait(false);
            try { await progressTask.ConfigureAwait(false); } catch { /* ignored */ }
            item.ActiveConnections = 0;
            onProgress?.Invoke(item);
        }
    }

    private static List<DownloadSegment> BuildInitialSegments(long totalBytes, bool supportsRanges, int desiredConnections)
    {
        if (!supportsRanges || totalBytes <= 0)
            return [];

        var maxUseful = (int)Math.Max(1, totalBytes / MinSegmentSize);
        var count = Math.Clamp(Math.Min(desiredConnections, maxUseful), 1, 32);
        var segments = new List<DownloadSegment>(count);

        var chunkSize = totalBytes / count;
        long start = 0;
        for (var i = 0; i < count; i++)
        {
            var end = i == count - 1 ? totalBytes - 1 : start + chunkSize - 1;
            segments.Add(new DownloadSegment
            {
                Index = i,
                Start = start,
                End = end,
                Downloaded = 0,
                IsCompleted = false
            });
            start = end + 1;
        }

        return segments;
    }

    private static async Task DownloadSegmentedAsync(
        HttpClient client,
        DownloadItem item,
        AppSettings settings,
        int timeoutSec,
        SpeedLimiter? globalLimiter,
        SpeedLimiter itemLimiter,
        CancellationToken ct)
    {
        var segLock = new object();
        var activeSet = new HashSet<int>();
        var activeCount = 0;
        var workerCount = Math.Clamp(item.ConnectionCount, 1, 32);
        var maxRetries = Math.Clamp(settings.MaxRetries, 1, 20);

        using SafeFileHandle fileHandle = File.OpenHandle(
            item.TempPath,
            FileMode.OpenOrCreate,
            FileAccess.Write,
            FileShare.ReadWrite,
            FileOptions.Asynchronous | FileOptions.RandomAccess);

        // Pre-allocate full file length so random-access writes never fragment unnecessarily
        if (RandomAccess.GetLength(fileHandle) < item.TotalBytes)
        {
            RandomAccess.SetLength(fileHandle, item.TotalBytes);
        }

        DownloadSegment? ClaimNextSegment()
        {
            lock (segLock)
            {
                // First pick any incomplete segment not currently assigned to a worker
                var free = item.Segments.FirstOrDefault(s => !s.IsCompleted && !activeSet.Contains(s.Index));
                if (free is not null)
                {
                    activeSet.Add(free.Index);
                    return free;
                }

                // Dynamic work-stealing: split the largest remaining active segment in half
                DownloadSegment? candidate = null;
                long maxRemaining = MinStealRemaining * 2;
                foreach (var s in item.Segments)
                {
                    if (s.IsCompleted) continue;
                    var remaining = s.TotalLength - s.Downloaded;
                    if (remaining >= maxRemaining)
                    {
                        maxRemaining = remaining;
                        candidate = s;
                    }
                }

                if (candidate is null) return null;

                var remainingBytes = candidate.TotalLength - candidate.Downloaded;
                var splitStart = candidate.CurrentOffset + (remainingBytes / 2);
                var oldEnd = candidate.End;
                candidate.End = splitStart - 1;

                var stolen = new DownloadSegment
                {
                    Index = item.Segments.Count,
                    Start = splitStart,
                    End = oldEnd,
                    Downloaded = 0,
                    IsCompleted = false
                };
                item.Segments.Add(stolen);
                activeSet.Add(stolen.Index);
                return stolen;
            }
        }

        void ReleaseSegment(int index)
        {
            lock (segLock)
            {
                activeSet.Remove(index);
            }
        }

        var workers = Enumerable.Range(0, workerCount).Select(async _ =>
        {
            var buffer = new byte[BufferSize];
            while (!ct.IsCancellationRequested)
            {
                var segment = ClaimNextSegment();
                if (segment is null) break;

                item.ActiveConnections = Interlocked.Increment(ref activeCount);
                try
                {
                    await DownloadSegmentWithRetryAsync(
                        client, item, segment, fileHandle, buffer, segLock,
                        maxRetries, timeoutSec, globalLimiter, itemLimiter, ct).ConfigureAwait(false);
                }
                finally
                {
                    ReleaseSegment(segment.Index);
                    var remaining = Interlocked.Decrement(ref activeCount);
                    item.ActiveConnections = Math.Max(0, remaining);
                }
            }
        }).ToList();

        // Use local counter so multiple simultaneous downloads don't share static count
        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private static async Task DownloadSegmentWithRetryAsync(
        HttpClient client,
        DownloadItem item,
        DownloadSegment segment,
        SafeFileHandle fileHandle,
        byte[] buffer,
        object segLock,
        int maxRetries,
        int timeoutSec,
        SpeedLimiter? globalLimiter,
        SpeedLimiter itemLimiter,
        CancellationToken ct)
    {
        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            long reqStart;
            long reqEnd;
            lock (segLock)
            {
                if (segment.CurrentOffset > segment.End)
                {
                    segment.IsCompleted = true;
                    return;
                }
                reqStart = segment.CurrentOffset;
                reqEnd = segment.End;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, item.EffectiveUrl);
                HttpClientFactory.ApplyHeaders(req, item);
                req.Headers.Range = new RangeHeaderValue(reqStart, reqEnd);

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode is not (HttpStatusCode.PartialContent or HttpStatusCode.OK))
                {
                    throw new HttpRequestException($"Unexpected status code {(int)resp.StatusCode} for range {reqStart}-{reqEnd}");
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

                // If server ignored Range header and sent 200 OK starting at 0, skip only if reqStart == 0
                if (resp.StatusCode == HttpStatusCode.OK && reqStart > 0)
                    throw new IOException("Server returned 200 OK instead of 206 Partial Content during resume.");

                while (true)
                {
                    long writePos;
                    long remainingAllowed;
                    lock (segLock)
                    {
                        writePos = segment.CurrentOffset;
                        remainingAllowed = (segment.End - writePos) + 1;
                        if (remainingAllowed <= 0)
                        {
                            segment.IsCompleted = true;
                            return;
                        }
                    }

                    var toRead = (int)Math.Min(buffer.Length, remainingAllowed);
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

                    int read;
                    try
                    {
                        read = await stream.ReadAsync(buffer.AsMemory(0, toRead), readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException($"Read stalled on segment {segment.Index}");
                    }

                    if (read == 0)
                    {
                        lock (segLock)
                        {
                            if (segment.CurrentOffset > segment.End)
                            {
                                segment.IsCompleted = true;
                                return;
                            }
                        }
                        throw new EndOfStreamException($"Premature EOF on segment {segment.Index} ({segment.CurrentOffset}/{segment.End})");
                    }

                    await SpeedLimiter.ThrottleDualAsync(read, globalLimiter, itemLimiter, ct).ConfigureAwait(false);

                    // Check again in case another worker stole the tail of this segment while reading
                    int bytesToWrite;
                    lock (segLock)
                    {
                        var stillAllowed = (segment.End - segment.CurrentOffset) + 1;
                        if (stillAllowed <= 0)
                        {
                            segment.IsCompleted = true;
                            return;
                        }
                        bytesToWrite = (int)Math.Min(read, stillAllowed);
                        writePos = segment.CurrentOffset;
                    }

                    await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesToWrite), writePos, ct).ConfigureAwait(false);

                    lock (segLock)
                    {
                        segment.Downloaded += bytesToWrite;
                        if (segment.CurrentOffset > segment.End)
                        {
                            segment.IsCompleted = true;
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception) when (attempt < maxRetries)
            {
                var backoffMs = Math.Min(8000, 350 * (int)Math.Pow(2, attempt - 1));
                await Task.Delay(backoffMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task DownloadSingleStreamAsync(
        HttpClient client,
        DownloadItem item,
        AppSettings settings,
        int timeoutSec,
        SpeedLimiter? globalLimiter,
        SpeedLimiter itemLimiter,
        CancellationToken ct)
    {
        var maxRetries = Math.Clamp(settings.MaxRetries, 1, 10);
        var buffer = new byte[BufferSize];
        item.ActiveConnections = 1;

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                item.DownloadedBytes = 0;
                using var req = new HttpRequestMessage(HttpMethod.Get, item.EffectiveUrl);
                HttpClientFactory.ApplyHeaders(req, item);

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                if (item.TotalBytes <= 0 && resp.Content.Headers.ContentLength is long len && len > 0)
                    item.TotalBytes = len;

                await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(item.TempPath, FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true);

                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                    int read;
                    try
                    {
                        read = await input.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException("Read stalled on single stream download.");
                    }

                    if (read == 0) break;

                    await SpeedLimiter.ThrottleDualAsync(read, globalLimiter, itemLimiter, ct).ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    item.DownloadedBytes += read;
                }

                item.TotalBytes = item.DownloadedBytes;
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch when (attempt < maxRetries)
            {
                await Task.Delay(Math.Min(5000, 400 * attempt), ct).ConfigureAwait(false);
            }
        }
    }
}
