using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LukaDownloader.Tests;

public sealed class MockHttpResponse
{
    public int StatusCode { get; set; } = 200;
    public string Reason { get; set; } = "OK";
    public string ContentType { get; set; } = "application/octet-stream";
    public byte[] Body { get; set; } = [];
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DropEarlyOnce { get; set; }
}

public sealed class MockHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<string, string, Dictionary<string, string>, MockHttpResponse> _handler;
    private readonly Task _acceptTask;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public MockHttpServer(Func<string, string, Dictionary<string, string>, MockHttpResponse> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            await using var stream = client.GetStream();
            var buf = new List<byte>();
            var tmp = new byte[4096];
            var endIdx = -1;
            while (endIdx < 0)
            {
                var r = await stream.ReadAsync(tmp, ct).ConfigureAwait(false);
                if (r == 0) return;
                buf.AddRange(tmp.AsSpan(0, r).ToArray());
                endIdx = FindEnd(buf);
            }

            var headerText = Encoding.ASCII.GetString(buf.ToArray(), 0, endIdx);
            var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;
            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return;
            var method = parts[0];
            var path = parts[1];

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var c = lines[i].IndexOf(':');
                if (c > 0) headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
            }

            var resp = _handler(method, path, headers);
            var sb = new StringBuilder();
            sb.Append($"HTTP/1.1 {resp.StatusCode} {resp.Reason}\r\n");
            sb.Append($"Content-Type: {resp.ContentType}\r\n");
            if (!resp.Headers.ContainsKey("Content-Length"))
                sb.Append($"Content-Length: {resp.Body.Length}\r\n");
            foreach (var kv in resp.Headers)
                sb.Append($"{kv.Key}: {kv.Value}\r\n");
            sb.Append("Connection: close\r\n\r\n");

            var hdrBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(hdrBytes, ct).ConfigureAwait(false);
            if (!method.Equals("HEAD", StringComparison.OrdinalIgnoreCase) && resp.Body.Length > 0)
            {
                if (resp.DropEarlyOnce)
                {
                    var half = Math.Max(1, resp.Body.Length / 2);
                    await stream.WriteAsync(resp.Body.AsMemory(0, half), ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }
                await stream.WriteAsync(resp.Body, ct).ConfigureAwait(false);
            }
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    private static int FindEnd(List<byte> data)
    {
        for (var i = 0; i <= data.Count - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    public static MockHttpResponse ServeRangeAwareFile(
        string method,
        byte[] payload,
        Dictionary<string, string> reqHeaders,
        bool supportRanges = true,
        string? contentDisposition = null)
    {
        var respHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (supportRanges) respHeaders["Accept-Ranges"] = "bytes";
        if (!string.IsNullOrWhiteSpace(contentDisposition)) respHeaders["Content-Disposition"] = contentDisposition;

        if (method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
        {
            respHeaders["Content-Length"] = payload.Length.ToString();
            return new MockHttpResponse { StatusCode = 200, Reason = "OK", Body = [], Headers = respHeaders };
        }

        if (supportRanges && reqHeaders.TryGetValue("Range", out var rangeVal) && rangeVal.StartsWith("bytes="))
        {
            var spec = rangeVal["bytes=".Length..].Split('-');
            var start = int.Parse(spec[0]);
            var end = string.IsNullOrWhiteSpace(spec[1]) ? payload.Length - 1 : Math.Min(int.Parse(spec[1]), payload.Length - 1);
            var slice = payload.AsSpan(start, (end - start) + 1).ToArray();
            respHeaders["Content-Range"] = $"bytes {start}-{end}/{payload.Length}";
            return new MockHttpResponse { StatusCode = 206, Reason = "Partial Content", Body = slice, Headers = respHeaders };
        }

        return new MockHttpResponse { StatusCode = 200, Reason = "OK", Body = payload, Headers = respHeaders };
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        _cts.Dispose();
    }
}
