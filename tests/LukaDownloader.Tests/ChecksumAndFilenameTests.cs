using System.Security.Cryptography;
using System.Text;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Tests;

public class ChecksumAndFilenameTests
{
    [Theory]
    [InlineData("MD5")]
    [InlineData("SHA1")]
    [InlineData("SHA256")]
    [InlineData("SHA512")]
    public async Task ChecksumService_VerifiesMatchAndMismatch(string alg)
    {
        var path = Path.GetTempFileName();
        try
        {
            var data = Encoding.UTF8.GetBytes("Luka Downloader checksum test payload!");
            await File.WriteAllBytesAsync(path, data);

            var expected = alg switch
            {
                "MD5" => Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant(),
                "SHA1" => Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant(),
                "SHA256" => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
                "SHA512" => Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant(),
                _ => throw new NotSupportedException()
            };

            var ok = await ChecksumService.VerifyAsync(path, alg, expected.ToUpperInvariant());
            Assert.True(ok.IsMatch);

            var bad = await ChecksumService.VerifyAsync(path, alg, new string('0', expected.Length));
            Assert.False(bad.IsMatch);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void FilenameResolver_ParsesRfc5987AndSanitizesAndCategorizes()
    {
        var cd = "attachment; filename=\"fallback.zip\"; filename*=UTF-8''Luka%20Report%202026.pdf";
        var resolved = FilenameResolver.Resolve("https://example.com/download", cd, "application/pdf");
        Assert.Equal("Luka Report 2026.pdf", resolved);

        var sanitized = FilenameResolver.Sanitize("CON.txt");
        Assert.StartsWith("_CON", sanitized);

        var dirty = FilenameResolver.Sanitize("bad:name*with?chars.mp4");
        Assert.DoesNotContain(":", dirty);
        Assert.DoesNotContain("*", dirty);
        Assert.DoesNotContain("?", dirty);

        var rules = CategoryRule.CreateDefaults(@"C:\Downloads");
        Assert.Equal("Videos", FilenameResolver.ResolveCategoryName("movie.mkv", rules));
        Assert.Equal("Compressed", FilenameResolver.ResolveCategoryName("backup.7z", rules));
        Assert.Equal("Torrents", FilenameResolver.ResolveCategoryName("magnet:?xt=urn:btih:1234", rules));
    }

    [Fact]
    public void FilenameResolver_DeduplicatesExistingFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_dedup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "notes.txt"), "hi");
            var next = FilenameResolver.DeduplicatePath(tempDir, "notes.txt");
            Assert.Equal("notes (1).txt", next);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void FilenameResolver_ParsesCustomExtensionsAndMatchesCustomCategory()
    {
        var parsed = FilenameResolver.ParseExtensions("pkg, .IPK; nsp *.bin .pkg");
        Assert.Equal([".pkg", ".ipk", ".nsp", ".bin"], parsed);

        var rules = CategoryRule.CreateDefaults(@"C:\Downloads");
        rules.Add(new CategoryRule
        {
            Name = "PS5 Games",
            FolderPath = @"D:\Games",
            Extensions = parsed
        });

        Assert.Equal("PS5 Games", FilenameResolver.ResolveCategoryName("my_game.pkg", rules));
        Assert.Equal("PS5 Games", FilenameResolver.ResolveCategoryName("https://cdn.example.com/app.ipk", rules));
    }
}
