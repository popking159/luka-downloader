using System.Text;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Tests;

public class BatchAndGrabberTests
{
    [Fact]
    public void ExpandPattern_NumericAndAlphaRanges()
    {
        var nums = BatchListService.ExpandPattern("https://example.com/img_[01-05].jpg");
        Assert.Equal(5, nums.Count);
        Assert.Equal("https://example.com/img_01.jpg", nums[0]);
        Assert.Equal("https://example.com/img_05.jpg", nums[4]);

        var alpha = BatchListService.ExpandPattern("https://example.com/part_[a-d].bin");
        Assert.Equal(4, alpha.Count);
        Assert.Contains("https://example.com/part_c.bin", alpha);
    }

    [Fact]
    public void BatchList_RoundTripsEf2AndJsonAndText()
    {
        var source = new List<BatchEntry>
        {
            new() { Url = "https://example.com/a.zip", Referer = "https://example.com/", Cookies = "sid=123" },
            new() { Url = "https://example.com/b.mp4", UserAgent = "CustomUA/1.0" }
        };

        var ef2 = BatchListService.ExportEf2(source);
        var parsedEf2 = BatchListService.ParseEf2(ef2);
        Assert.Equal(2, parsedEf2.Count);
        Assert.Equal("sid=123", parsedEf2[0].Cookies);
        Assert.Equal("CustomUA/1.0", parsedEf2[1].UserAgent);

        var json = BatchListService.ExportJson(source);
        var parsedJson = BatchListService.ParseJson(json);
        Assert.Equal(2, parsedJson.Count);
        Assert.Equal("https://example.com/b.mp4", parsedJson[1].Url);

        var txt = BatchListService.ExportText(source);
        var parsedTxt = BatchListService.ParseText(txt);
        Assert.Equal(2, parsedTxt.Count);
    }

    [Fact]
    public async Task SiteGrabber_RespectsSameDomainAndExtensionFilter()
    {
        const string html = """
            <html><body>
              <a href="/files/report.pdf">Report</a>
              <a href="/files/archive.zip">Archive</a>
              <a href="https://other.example.org/external.pdf">External</a>
              <img src="/img/banner.png" />
            </body></html>
            """;

        using var server = new MockHttpServer((_, path, _) => path == "/"
            ? new MockHttpResponse { ContentType = "text/html", Body = Encoding.UTF8.GetBytes(html) }
            : new MockHttpResponse { StatusCode = 404, Reason = "Not Found" });

        var grabber = new SiteGrabber();
        var results = await grabber.CrawlAsync($"{server.BaseUrl}/", new AppSettings(), new GrabberOptions
        {
            MaxDepth = 1,
            SameDomainOnly = true,
            ExtensionFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdf", ".zip" }
        });

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.FileName == "report.pdf");
        Assert.Contains(results, r => r.FileName == "archive.zip");
        Assert.DoesNotContain(results, r => r.Url.Contains("other.example.org"));
    }
}
