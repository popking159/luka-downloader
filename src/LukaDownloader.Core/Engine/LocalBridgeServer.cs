using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class BridgeDownloadRequest
{
    public string Url { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string? Referer { get; set; }
    public string? Cookies { get; set; }
    public string? UserAgent { get; set; }
    public bool AutoStart { get; set; } = true;
    public bool OpenDialog { get; set; }
}

public sealed class BridgeGrabRequest
{
    public string PageUrl { get; set; } = string.Empty;
    public List<string>? Links { get; set; }
}

/// <summary>
/// Lightweight loopback-only HTTP/1.1 bridge server for browser extension integration.
/// Requires no Administrator privileges or URLACL registration.
/// </summary>
public sealed class LocalBridgeServer : IDisposable
{
    private const string TokenHeaderName = "X-Luka-Token";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly Func<string> _getToken;
    private readonly DownloadManager _manager;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;
    public DateTimeOffset? LastClientActivity { get; private set; }

    public event Action<BridgeDownloadRequest>? MediaReceived;
    public event Action<BridgeDownloadRequest>? TorrentReceived;
    public event Action<BridgeGrabRequest>? GrabReceived;

    public LocalBridgeServer(DownloadManager manager, Func<string> getToken)
    {
        _manager = manager;
        _getToken = getToken;
    }

    public void Start(int port)
    {
        Stop();
        Port = port;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }
        try { _listener?.Stop(); } catch { /* ignore */ }
        _listener = null;
        _acceptTask = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            LastClientActivity = DateTimeOffset.UtcNow;

            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;

            await using var stream = client.GetStream();
            var request = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
            if (request is null) return;

            var (method, path, headers, body) = request.Value;

            // Handle CORS preflight for browser extensions
            if (method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, 204, "No Content", "", ct).ConfigureAwait(false);
                return;
            }

            // Health endpoint does not require token so extension can display online/offline state
            if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) && path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                LastClientActivity = DateTimeOffset.UtcNow;
                var payload = JsonSerializer.Serialize(new
                {
                    app = "Luka Downloader",
                    version = SelfUpdater.CurrentVersion,
                    status = "ok"
                }, JsonOptions);
                await WriteResponseAsync(stream, 200, "OK", payload, ct).ConfigureAwait(false);
                return;
            }

            // All other endpoints strictly require valid X-Luka-Token
            var expectedToken = _getToken();
            if (!headers.TryGetValue(TokenHeaderName, out var suppliedToken) ||
                string.IsNullOrWhiteSpace(expectedToken) ||
                !string.Equals(suppliedToken.Trim(), expectedToken.Trim(), StringComparison.Ordinal))
            {
                await WriteResponseAsync(stream, 401, "Unauthorized", "{\"error\":\"Invalid or missing X-Luka-Token\"}", ct).ConfigureAwait(false);
                return;
            }

            LastClientActivity = DateTimeOffset.UtcNow;

            try
            {
                if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/status", StringComparison.OrdinalIgnoreCase))
                {
                    var items = _manager.GetAllItems();
                    var active = items.Count(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging);
                    var speed = items.Sum(x => x.SpeedBytesPerSec);
                    var payload = JsonSerializer.Serialize(new
                    {
                        activeCount = active,
                        totalCount = items.Count,
                        totalSpeedBytesPerSec = speed
                    }, JsonOptions);
                    await WriteResponseAsync(stream, 200, "OK", payload, ct).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/download", StringComparison.OrdinalIgnoreCase))
                {
                    var req = JsonSerializer.Deserialize<BridgeDownloadRequest>(body, JsonOptions);
                    if (req is null || string.IsNullOrWhiteSpace(req.Url))
                    {
                        await WriteResponseAsync(stream, 400, "Bad Request", "{\"error\":\"Missing url\"}", ct).ConfigureAwait(false);
                        return;
                    }

                    if (req.OpenDialog && DownloadManager.DetectProtocol(req.Url.Trim()) == DownloadProtocol.Torrent && TorrentReceived is not null)
                    {
                        TorrentReceived.Invoke(req);
                        await WriteResponseAsync(stream, 200, "OK", "{\"ok\":true}", ct).ConfigureAwait(false);
                        return;
                    }

                    var item = new DownloadItem
                    {
                        Url = req.Url.Trim(),
                        FileName = string.IsNullOrWhiteSpace(req.FileName) ? string.Empty : FilenameResolver.Sanitize(req.FileName),
                        Referer = req.Referer,
                        Cookies = req.Cookies,
                        UserAgent = req.UserAgent,
                        Protocol = DownloadManager.DetectProtocol(req.Url.Trim())
                    };
                    var added = _manager.AddDownload(item, startNow: req.AutoStart);
                    var payload = JsonSerializer.Serialize(new { ok = true, id = added.Id }, JsonOptions);
                    await WriteResponseAsync(stream, 200, "OK", payload, ct).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/torrent", StringComparison.OrdinalIgnoreCase))
                {
                    var req = JsonSerializer.Deserialize<BridgeDownloadRequest>(body, JsonOptions);
                    if (req is null || string.IsNullOrWhiteSpace(req.Url))
                    {
                        await WriteResponseAsync(stream, 400, "Bad Request", "{\"error\":\"Missing url\"}", ct).ConfigureAwait(false);
                        return;
                    }

                    if (TorrentReceived is not null)
                    {
                        TorrentReceived.Invoke(req);
                        await WriteResponseAsync(stream, 200, "OK", "{\"ok\":true}", ct).ConfigureAwait(false);
                        return;
                    }

                    var item = new DownloadItem
                    {
                        Url = req.Url.Trim(),
                        FileName = string.IsNullOrWhiteSpace(req.FileName) ? string.Empty : FilenameResolver.Sanitize(req.FileName),
                        Referer = req.Referer,
                        Cookies = req.Cookies,
                        UserAgent = req.UserAgent,
                        Category = "Torrents",
                        Protocol = DownloadProtocol.Torrent,
                        ConnectionCount = 1
                    };
                    var added = _manager.AddDownload(item, startNow: req.AutoStart);
                    var payload = JsonSerializer.Serialize(new { ok = true, id = added.Id }, JsonOptions);
                    await WriteResponseAsync(stream, 200, "OK", payload, ct).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/media", StringComparison.OrdinalIgnoreCase))
                {
                    var req = JsonSerializer.Deserialize<BridgeDownloadRequest>(body, JsonOptions);
                    if (req is null || string.IsNullOrWhiteSpace(req.Url))
                    {
                        await WriteResponseAsync(stream, 400, "Bad Request", "{\"error\":\"Missing url\"}", ct).ConfigureAwait(false);
                        return;
                    }

                    if (MediaReceived is not null)
                    {
                        MediaReceived.Invoke(req);
                    }
                    else
                    {
                        var item = new DownloadItem
                        {
                            Url = req.Url.Trim(),
                            Referer = req.Referer,
                            Cookies = req.Cookies,
                            UserAgent = req.UserAgent,
                            Protocol = DownloadManager.DetectProtocol(req.Url.Trim())
                        };
                        _manager.AddDownload(item, startNow: true);
                    }

                    await WriteResponseAsync(stream, 200, "OK", "{\"ok\":true}", ct).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && path.Equals("/api/grab", StringComparison.OrdinalIgnoreCase))
                {
                    var req = JsonSerializer.Deserialize<BridgeGrabRequest>(body, JsonOptions);
                    if (req is null || string.IsNullOrWhiteSpace(req.PageUrl))
                    {
                        await WriteResponseAsync(stream, 400, "Bad Request", "{\"error\":\"Missing pageUrl\"}", ct).ConfigureAwait(false);
                        return;
                    }

                    GrabReceived?.Invoke(req);
                    await WriteResponseAsync(stream, 200, "OK", "{\"ok\":true}", ct).ConfigureAwait(false);
                    return;
                }

                await WriteResponseAsync(stream, 404, "Not Found", "{\"error\":\"Endpoint not found\"}", ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var err = JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
                await WriteResponseAsync(stream, 500, "Internal Server Error", err, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Headers, string Body)?> ReadHttpRequestAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var buffer = new List<byte>(4096);
        var chunk = new byte[4096];
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) return null;
            buffer.AddRange(chunk.AsSpan(0, read).ToArray());
            if (buffer.Count > 64 * 1024) return null; // Reject oversized headers
            headerEnd = FindHeaderEnd(buffer);
        }

        var headerText = Encoding.ASCII.GetString(buffer.ToArray(), 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;
        var method = requestLine[0];
        var rawPath = requestLine[1];
        var qIdx = rawPath.IndexOf('?');
        var path = qIdx >= 0 ? rawPath[..qIdx] : rawPath;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var key = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            headers[key] = value;
        }

        var contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var lenStr))
            int.TryParse(lenStr, out contentLength);

        contentLength = Math.Clamp(contentLength, 0, 2 * 1024 * 1024);
        var bodyStart = headerEnd + 4;
        var bodyBytes = new List<byte>(contentLength);
        if (buffer.Count > bodyStart)
            bodyBytes.AddRange(buffer.Skip(bodyStart));

        while (bodyBytes.Count < contentLength)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;
            bodyBytes.AddRange(chunk.AsSpan(0, read).ToArray());
        }

        var body = contentLength > 0
            ? Encoding.UTF8.GetString(bodyBytes.Take(contentLength).ToArray())
            : string.Empty;

        return (method, path, headers, body);
    }

    private static int FindHeaderEnd(List<byte> data)
    {
        for (var i = 0; i <= data.Count - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string reason, string jsonBody, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
        var header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Headers: Content-Type, X-Luka-Token\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Connection: close\r\n\r\n";

        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Stop();
    }
}
