using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public static class HttpClientFactory
{
    public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) LukaDownloader/1.0";

    public static HttpClient Create(AppSettings settings, TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 120)),
            UseCookies = false
        };

        if (settings.ProxyEnabled && !string.IsNullOrWhiteSpace(settings.ProxyHost))
        {
            var scheme = settings.ProxyType == ProxyType.Socks5 ? "socks5" : "http";
            var proxyUri = new Uri($"{scheme}://{settings.ProxyHost.Trim()}:{settings.ProxyPort}");
            var proxy = new WebProxy(proxyUri);
            if (!string.IsNullOrEmpty(settings.ProxyUsername))
            {
                proxy.Credentials = new NetworkCredential(settings.ProxyUsername, settings.ProxyPassword ?? string.Empty);
            }
            handler.Proxy = proxy;
            handler.UseProxy = true;
        }

        return new HttpClient(handler)
        {
            Timeout = timeout ?? Timeout.InfiniteTimeSpan
        };
    }

    public static void ApplyHeaders(HttpRequestMessage request, DownloadItem item)
    {
        var ua = string.IsNullOrWhiteSpace(item.UserAgent) ? DefaultUserAgent : item.UserAgent;
        request.Headers.TryAddWithoutValidation("User-Agent", ua);

        if (!string.IsNullOrWhiteSpace(item.Referer))
            request.Headers.TryAddWithoutValidation("Referer", item.Referer);

        if (!string.IsNullOrWhiteSpace(item.Cookies))
            request.Headers.TryAddWithoutValidation("Cookie", item.Cookies);

        if (!string.IsNullOrWhiteSpace(item.Username))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{item.Username}:{item.Password ?? string.Empty}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        foreach (var kv in item.CustomHeaders)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            request.Headers.Remove(kv.Key);
            request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
    }
}
