using System.Net;
using System.Text;
using LukaDownloader.Core.Engine;

namespace LukaDownloader.Tests;

public class LocalBridgeServerTests
{
    [Fact]
    public async Task Bridge_HealthOk_UnauthorizedRejected_ValidTokenEnqueues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_bridge_{Guid.NewGuid():N}");
        try
        {
            var store = new StateStore(tempDir);
            await using var manager = new DownloadManager(store);
            await manager.InitializeAsync();

            using var bridge = new LocalBridgeServer(manager, () => "secret-token-123");
            bridge.Start(0);

            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{bridge.Port}";

            // 1. Health endpoint works without token
            var health = await http.GetStringAsync($"{baseUrl}/health");
            Assert.Contains("Luka Downloader", health);

            // 2. Unauthorized download request returns 401
            using var badReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/download")
            {
                Content = new StringContent("{\"url\":\"https://example.com/a.zip\"}", Encoding.UTF8, "application/json")
            };
            using var badResp = await http.SendAsync(badReq);
            Assert.Equal(HttpStatusCode.Unauthorized, badResp.StatusCode);

            // 3. Valid token enqueues item and returns 200
            using var goodReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/download")
            {
                Content = new StringContent("{\"url\":\"https://example.com/a.zip\",\"fileName\":\"a.zip\",\"autoStart\":false}", Encoding.UTF8, "application/json")
            };
            goodReq.Headers.Add("X-Luka-Token", "secret-token-123");
            using var goodResp = await http.SendAsync(goodReq);
            Assert.Equal(HttpStatusCode.OK, goodResp.StatusCode);

            Assert.Single(manager.GetAllItems());
            Assert.Equal("a.zip", manager.GetAllItems()[0].FileName);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task LocalBridgeServer_TorrentEndpoint_InvokesTorrentReceivedEvent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_bridge_tor_{Guid.NewGuid():N}");
        try
        {
            var store = new StateStore(tempDir);
            await using var manager = new DownloadManager(store);
            await manager.InitializeAsync();

            using var bridge = new LocalBridgeServer(manager, () => "tor-secret-456");
            BridgeDownloadRequest? received = null;
            bridge.TorrentReceived += req => received = req;
            bridge.Start(0);

            const string magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Sample";
            using var http = new HttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{bridge.Port}/api/torrent")
            {
                Content = new StringContent(
                    $"{{\"url\":\"{magnet}\",\"openDialog\":true}}",
                    Encoding.UTF8,
                    "application/json")
            };
            req.Headers.Add("X-Luka-Token", "tor-secret-456");
            using var resp = await http.SendAsync(req);

            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.NotNull(received);
            Assert.Equal(magnet, received!.Url);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
