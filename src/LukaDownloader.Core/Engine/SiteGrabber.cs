using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class GrabberOptions
{
    public int MaxDepth { get; set; } = 1;
    public int MaxPages { get; set; } = 25;
    public int Concurrency { get; set; } = 4;
    public bool SameDomainOnly { get; set; } = true;
    public HashSet<string>? ExtensionFilter { get; set; }
}

public sealed partial class SiteGrabber
{
    private static readonly HashSet<string> SkippedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "javascript", "mailto", "tel", "data", "blob", "about", "chrome"
    };

    public async Task<List<GrabberResult>> CrawlAsync(
        string startUrl,
        AppSettings settings,
        GrabberOptions? options = null,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        options ??= new GrabberOptions();
        if (!Uri.TryCreate(startUrl, UriKind.Absolute, out var rootUri))
            throw new ArgumentException("Invalid start URL.", nameof(startUrl));

        using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 60)));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", HttpClientFactory.DefaultUserAgent);

        var visitedPages = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var results = new ConcurrentDictionary<string, GrabberResult>(StringComparer.OrdinalIgnoreCase);
        var queue = new ConcurrentQueue<(Uri Url, int Depth)>();
        queue.Enqueue((rootUri, 0));
        visitedPages.TryAdd(StripFragment(rootUri), 1);

        var pagesCrawled = 0;

        while (!queue.IsEmpty && pagesCrawled < options.MaxPages && !ct.IsCancellationRequested)
        {
            var batch = new List<(Uri Url, int Depth)>();
            while (batch.Count < Math.Clamp(options.Concurrency, 1, 10) && queue.TryDequeue(out var next))
                batch.Add(next);

            await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, batch.Count), CancellationToken = ct },
                async (entry, token) =>
                {
                    var count = Interlocked.Increment(ref pagesCrawled);
                    if (count > options.MaxPages) return;

                    status?.Report($"Scanning ({count}/{options.MaxPages}): {entry.Url}");
                    string html;
                    try
                    {
                        using var resp = await client.GetAsync(entry.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode) return;

                        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                        if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(mediaType))
                        {
                            // Direct downloadable file encountered while crawling
                            AddResult(entry.Url.ToString(), entry.Url.ToString(), Path.GetFileName(entry.Url.AbsolutePath), settings, options, results);
                            return;
                        }

                        html = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    }
                    catch
                    {
                        return;
                    }

                    foreach (var (rawLink, linkText, isMediaTag) in ExtractLinks(html))
                    {
                        if (string.IsNullOrWhiteSpace(rawLink) || rawLink.StartsWith('#')) continue;
                        if (!Uri.TryCreate(entry.Url, WebUtility.HtmlDecode(rawLink), out var resolved)) continue;
                        if (SkippedSchemes.Contains(resolved.Scheme)) continue;
                        if (resolved.Scheme is not ("http" or "https")) continue;

                        if (options.SameDomainOnly && !resolved.Host.Equals(rootUri.Host, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var cleanUrl = StripFragment(resolved);
                        var ext = Path.GetExtension(resolved.AbsolutePath).ToLowerInvariant();
                        var isHtmlLike = string.IsNullOrEmpty(ext) || ext is ".html" or ".htm" or ".php" or ".asp" or ".aspx" or ".jsp";

                        if (isMediaTag || (!isHtmlLike && ext.Length <= 8))
                        {
                            AddResult(cleanUrl, entry.Url.ToString(), linkText, settings, options, results);
                        }

                        if (isHtmlLike && entry.Depth + 1 < options.MaxDepth && visitedPages.Count < options.MaxPages * 3)
                        {
                            if (visitedPages.TryAdd(cleanUrl, 1))
                                queue.Enqueue((new Uri(cleanUrl), entry.Depth + 1));
                        }
                    }
                }).ConfigureAwait(false);
        }

        status?.Report($"Found {results.Count} downloadable file(s).");
        return results.Values
            .OrderBy(r => r.Category)
            .ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void AddResult(
        string url,
        string sourcePage,
        string linkText,
        AppSettings settings,
        GrabberOptions options,
        ConcurrentDictionary<string, GrabberResult> results)
    {
        var fileName = FilenameResolver.Resolve(url);
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (options.ExtensionFilter is { Count: > 0 } && !options.ExtensionFilter.Contains(ext))
            return;

        var category = FilenameResolver.ResolveCategoryName(fileName, settings.Categories);
        results.TryAdd(url, new GrabberResult
        {
            Url = url,
            FileName = fileName,
            Extension = ext,
            Category = category,
            LinkText = string.IsNullOrWhiteSpace(linkText) ? fileName : linkText.Trim(),
            SourcePage = sourcePage,
            IsSelected = true
        });
    }

    public static IEnumerable<(string Url, string Text, bool IsMedia)> ExtractLinks(string html)
    {
        foreach (Match m in AnchorRegex().Matches(html))
        {
            var href = m.Groups[1].Value;
            var text = StripTagsRegex().Replace(m.Groups[2].Value, " ").Trim();
            yield return (href, WebUtility.HtmlDecode(text), false);
        }

        foreach (Match m in MediaSrcRegex().Matches(html))
        {
            var src = m.Groups[1].Value;
            yield return (src, string.Empty, true);
        }

        foreach (Match m in ImgSrcRegex().Matches(html))
        {
            var src = m.Groups[1].Value;
            yield return (src, string.Empty, true);
        }
    }

    private static string StripFragment(Uri uri)
    {
        var b = new UriBuilder(uri) { Fragment = string.Empty };
        return b.Uri.ToString();
    }

    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorRegex();

    [GeneratedRegex(@"<(?:video|audio|source)\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex MediaSrcRegex();

    [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ImgSrcRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex StripTagsRegex();
}
