using System.Security.Cryptography;
using System.Text;
using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Tests;

public class HlsDownloaderTests
{
    private static byte[] EncryptAes128Cbc(byte[] plain, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var enc = aes.CreateEncryptor();
        return enc.TransformFinalBlock(plain, 0, plain.Length);
    }

    [Fact]
    public void ParseMasterPlaylist_ExtractsVariants()
    {
        const string m3u8 = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360
            low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1920x1080
            high/index.m3u8
            """;

        var pl = HlsDownloader.ParsePlaylist(m3u8, "https://cdn.example.com/video/master.m3u8");
        Assert.True(pl.IsMaster);
        Assert.Equal(2, pl.Variants.Count);
        Assert.Equal("https://cdn.example.com/video/high/index.m3u8", pl.Variants[1].Url);
        Assert.Equal(1080, pl.Variants[1].Height);
    }

    [Fact]
    public async Task EncryptedHls_DownloadsDecryptsAndMergesExactBytes()
    {
        var key = RandomNumberGenerator.GetBytes(16);
        var iv = RandomNumberGenerator.GetBytes(16);
        var ivHex = "0x" + Convert.ToHexString(iv);

        var seg0Plain = RandomNumberGenerator.GetBytes(32768);
        var seg1Plain = RandomNumberGenerator.GetBytes(24576);
        var seg0Enc = EncryptAes128Cbc(seg0Plain, key, iv);
        var seg1Enc = EncryptAes128Cbc(seg1Plain, key, iv);

        var master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1500000,RESOLUTION=1280x720\nmedia.m3u8\n";
        var media = $"""
            #EXTM3U
            #EXT-X-VERSION:3
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-KEY:METHOD=AES-128,URI="key.bin",IV={ivHex}
            #EXTINF:4.0,
            seg0.ts
            #EXTINF:4.0,
            seg1.ts
            #EXT-X-ENDLIST
            """;

        using var server = new MockHttpServer((_, path, _) => path switch
        {
            "/master.m3u8" => new MockHttpResponse { ContentType = "application/vnd.apple.mpegurl", Body = Encoding.UTF8.GetBytes(master) },
            "/media.m3u8" => new MockHttpResponse { ContentType = "application/vnd.apple.mpegurl", Body = Encoding.UTF8.GetBytes(media) },
            "/key.bin" => new MockHttpResponse { Body = key },
            "/seg0.ts" => new MockHttpResponse { Body = seg0Enc },
            "/seg1.ts" => new MockHttpResponse { Body = seg1Enc },
            _ => new MockHttpResponse { StatusCode = 404, Reason = "Not Found" }
        });

        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_hls_{Guid.NewGuid():N}");
        try
        {
            var hls = new HlsDownloader();
            var item = new DownloadItem
            {
                Url = $"{server.BaseUrl}/master.m3u8",
                SaveDirectory = tempDir,
                Protocol = DownloadProtocol.Hls,
                ConnectionCount = 2
            };

            await hls.DownloadAsync(item, new AppSettings(), ffmpegPath: null, null, null, CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, item.Status);
            var actual = await File.ReadAllBytesAsync(item.FullPath);
            var expected = seg0Plain.Concat(seg1Plain).ToArray();
            Assert.Equal(expected, actual);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
