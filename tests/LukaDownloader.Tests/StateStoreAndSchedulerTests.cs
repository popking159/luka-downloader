using LukaDownloader.Core.Engine;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Tests;

public class StateStoreAndSchedulerTests
{
    [Fact]
    public async Task StateStore_EncryptsSecretsOnDiskAndRoundTrips()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"luka_store_{Guid.NewGuid():N}");
        try
        {
            var store = new StateStore(tempDir);
            var settings = new AppSettings
            {
                ProxyEnabled = true,
                ProxyHost = "127.0.0.1",
                ProxyPort = 8080,
                ProxyUsername = "user1",
                ProxyPassword = "SuperSecretPassword!"
            };
            await store.SaveSettingsAsync(settings);

            var rawSettingsJson = await File.ReadAllTextAsync(Path.Combine(tempDir, "settings.json"));
            Assert.DoesNotContain("SuperSecretPassword!", rawSettingsJson);
            Assert.Contains("ENC:v1:", rawSettingsJson);

            var loadedSettings = await store.LoadSettingsAsync();
            Assert.Equal("SuperSecretPassword!", loadedSettings.ProxyPassword);

            var items = new List<DownloadItem>
            {
                new()
                {
                    Url = "https://example.com/private.zip",
                    FileName = "private.zip",
                    Cookies = "auth=topsecretcookie",
                    Password = "ftpPassword42",
                    Status = DownloadStatus.Downloading
                }
            };
            await store.SaveDownloadsAsync(items);

            var rawDownloadsJson = await File.ReadAllTextAsync(Path.Combine(tempDir, "downloads.json"));
            Assert.DoesNotContain("topsecretcookie", rawDownloadsJson);
            Assert.DoesNotContain("ftpPassword42", rawDownloadsJson);

            var loadedItems = await store.LoadDownloadsAsync();
            Assert.Single(loadedItems);
            Assert.Equal("auth=topsecretcookie", loadedItems[0].Cookies);
            Assert.Equal("ftpPassword42", loadedItems[0].Password);
            Assert.Equal(DownloadStatus.Paused, loadedItems[0].Status);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Scheduler_MatchesDailyAndWeekdaysCorrectly()
    {
        var q = new QueueConfig
        {
            Name = "Night",
            ScheduleEnabled = true,
            StartTimeEnabled = true,
            StartTime = new TimeSpan(2, 0, 0),
            RepeatMode = ScheduleRepeatMode.Weekdays
        };

        var monday = new DateTime(2026, 1, 5, 2, 0, 30); // Monday 02:00:30
        var saturday = new DateTime(2026, 1, 10, 2, 0, 30); // Saturday 02:00:30
        var tooEarly = new DateTime(2026, 1, 5, 1, 55, 0);

        Assert.True(SchedulerService.ShouldTrigger(q, monday, true, q.StartTime, null));
        Assert.False(SchedulerService.ShouldTrigger(q, monday, true, q.StartTime, monday.Date));
        Assert.False(SchedulerService.ShouldTrigger(q, saturday, true, q.StartTime, null));
        Assert.False(SchedulerService.ShouldTrigger(q, tooEarly, true, q.StartTime, null));
    }

    [Fact]
    public void SelfUpdater_ComparesTwoDigitVersionFormatCorrectly()
    {
        Assert.True(SelfUpdater.CompareVersions("1.00.01", "1.00.00") > 0);
        Assert.True(SelfUpdater.CompareVersions("1.00.00", "1.00.00") == 0);
        Assert.True(SelfUpdater.CompareVersions("1.00.00", "1.00.01") < 0);
        Assert.True(SelfUpdater.CompareVersions("1.01.00", "1.00.99") > 0);
    }
}
