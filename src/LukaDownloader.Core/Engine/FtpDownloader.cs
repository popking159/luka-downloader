using System.Net;
using FluentFTP;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

public sealed class FtpDownloader
{
    private const int BufferSize = 64 * 1024;

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        SpeedLimiter? globalLimiter,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        var uri = new Uri(item.EffectiveUrl);
        var host = uri.Host;
        var port = uri.IsDefaultPort ? (uri.Scheme.Equals("ftps", StringComparison.OrdinalIgnoreCase) ? 990 : 21) : uri.Port;
        var remotePath = Uri.UnescapeDataString(uri.AbsolutePath);

        var user = !string.IsNullOrWhiteSpace(item.Username)
            ? item.Username
            : (!string.IsNullOrEmpty(uri.UserInfo) ? Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]) : "anonymous");
        var pass = !string.IsNullOrWhiteSpace(item.Password)
            ? item.Password
            : (uri.UserInfo.Contains(':') ? Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[1]) : "luka@downloader.local");

        var itemLimiter = new SpeedLimiter(item.PerDownloadSpeedLimitBytes);

        using var ftp = new AsyncFtpClient(host, user, pass, port);
        if (uri.Scheme.Equals("ftps", StringComparison.OrdinalIgnoreCase))
        {
            ftp.Config.EncryptionMode = FtpEncryptionMode.Auto;
            ftp.Config.ValidateAnyCertificate = true;
        }
        ftp.Config.ConnectTimeout = Math.Clamp(settings.TimeoutSeconds, 5, 120) * 1000;
        ftp.Config.ReadTimeout = Math.Clamp(settings.TimeoutSeconds, 5, 120) * 1000;

        item.Status = DownloadStatus.Probing;
        item.ErrorMessage = null;
        onProgress?.Invoke(item);

        await ftp.Connect(ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(item.FileName))
        {
            var suggested = FilenameResolver.Resolve(item.EffectiveUrl);
            Directory.CreateDirectory(item.SaveDirectory);
            item.FileName = FilenameResolver.DeduplicatePath(item.SaveDirectory, suggested);
        }
        item.Category = FilenameResolver.ResolveCategoryName(item.FileName, settings.Categories);

        var fileSize = await ftp.GetFileSize(remotePath, -1, ct).ConfigureAwait(false);
        item.TotalBytes = fileSize;
        item.SupportsResume = fileSize > 0;

        Directory.CreateDirectory(item.SaveDirectory);

        long restartOffset = 0;
        if (item.SupportsResume && File.Exists(item.TempPath))
        {
            var existingLen = new FileInfo(item.TempPath).Length;
            if (existingLen > 0 && existingLen < fileSize)
                restartOffset = existingLen;
        }

        item.DownloadedBytes = restartOffset;
        item.Status = DownloadStatus.Downloading;
        item.ActiveConnections = 1;
        onProgress?.Invoke(item);

        var buffer = new byte[BufferSize];
        var lastSampleBytes = item.DownloadedBytes;
        var lastSampleTick = Environment.TickCount64;

        await using var remoteStream = await ftp.OpenRead(remotePath, FtpDataType.Binary, restartOffset, fileSize, ct).ConfigureAwait(false);
        await using var localStream = new FileStream(
            item.TempPath,
            restartOffset > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            BufferSize,
            useAsync: true);

        try
        {
            while (true)
            {
                var read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;

                itemLimiter.BytesPerSecond = item.PerDownloadSpeedLimitBytes;
                await SpeedLimiter.ThrottleDualAsync(read, globalLimiter, itemLimiter, ct).ConfigureAwait(false);
                await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                item.DownloadedBytes += read;

                var now = Environment.TickCount64;
                if (now - lastSampleTick >= 250)
                {
                    var dt = (now - lastSampleTick) / 1000.0;
                    var delta = item.DownloadedBytes - lastSampleBytes;
                    lastSampleBytes = item.DownloadedBytes;
                    lastSampleTick = now;

                    var speed = delta / Math.Max(0.05, dt);
                    item.SpeedBytesPerSec = item.SpeedBytesPerSec <= 0 ? speed : item.SpeedBytesPerSec * 0.6 + speed * 0.4;
                    item.EtaSeconds = item.TotalBytes > 0 && item.SpeedBytesPerSec > 1
                        ? (item.TotalBytes - item.DownloadedBytes) / item.SpeedBytesPerSec
                        : -1;
                    onProgress?.Invoke(item);
                }
            }
        }
        finally
        {
            item.ActiveConnections = 0;
        }

        await localStream.FlushAsync(ct).ConfigureAwait(false);
        localStream.Close();

        if (File.Exists(item.FullPath))
            File.Delete(item.FullPath);
        File.Move(item.TempPath, item.FullPath, overwrite: true);

        item.TotalBytes = item.DownloadedBytes;
        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTimeOffset.UtcNow;
        item.SpeedBytesPerSec = 0;
        item.EtaSeconds = 0;
        onProgress?.Invoke(item);
    }
}
