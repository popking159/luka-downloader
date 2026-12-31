using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LukaDownloader.Core.Models;

namespace LukaDownloader.Core.Engine;

/// <summary>
/// Atomic JSON state persistence with AES-GCM encryption for stored secrets (passwords & cookies).
/// </summary>
public sealed class StateStore
{
    private const string EncryptedPrefix = "ENC:v1:";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _baseDir;
    private readonly string _settingsPath;
    private readonly string _downloadsPath;
    private readonly string _keyPath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private byte[]? _cachedKey;

    public StateStore(string? baseDirectory = null)
    {
        _baseDir = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LukaDownloader");
        Directory.CreateDirectory(_baseDir);
        _settingsPath = Path.Combine(_baseDir, "settings.json");
        _downloadsPath = Path.Combine(_baseDir, "downloads.json");
        _keyPath = Path.Combine(_baseDir, "secrets.key");
    }

    public string BaseDirectory => _baseDir;
    public string ToolsDirectory => Path.Combine(_baseDir, "tools");

    public async Task<AppSettings> LoadSettingsAsync()
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            var json = await File.ReadAllTextAsync(_settingsPath).ConfigureAwait(false);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.ProxyPassword = Unprotect(settings.ProxyPassword);
            if (string.IsNullOrWhiteSpace(settings.BridgeToken))
                settings.BridgeToken = AppSettings.GenerateBridgeToken();
            if (settings.Categories.Count == 0)
                settings.Categories = CategoryRule.CreateDefaults(settings.DefaultDownloadFolder);
            if (settings.Queues.Count == 0)
                settings.Queues = [new QueueConfig { Name = "Main Queue", MaxConcurrentDownloads = 3, IsRunning = true }];
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveSettingsAsync(AppSettings settings)
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Clone minimally so in-memory ProxyPassword remains plaintext
            var rawJson = JsonSerializer.Serialize(settings, JsonOptions);
            var clone = JsonSerializer.Deserialize<AppSettings>(rawJson, JsonOptions)!;
            clone.ProxyPassword = Protect(clone.ProxyPassword);
            var finalJson = JsonSerializer.Serialize(clone, JsonOptions);
            await AtomicWriteAsync(_settingsPath, finalJson).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<List<DownloadItem>> LoadDownloadsAsync()
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(_downloadsPath))
                return [];

            var json = await File.ReadAllTextAsync(_downloadsPath).ConfigureAwait(false);
            var items = JsonSerializer.Deserialize<List<DownloadItem>>(json, JsonOptions) ?? [];
            foreach (var item in items)
            {
                item.Password = Unprotect(item.Password);
                item.Cookies = Unprotect(item.Cookies);
                // Any download that was mid-flight when the app closed returns to Paused state cleanly.
                if (item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging)
                {
                    item.Status = DownloadStatus.Paused;
                    item.SpeedBytesPerSec = 0;
                    item.ActiveConnections = 0;
                }
            }
            return items;
        }
        catch
        {
            return [];
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveDownloadsAsync(IEnumerable<DownloadItem> items)
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var rawJson = JsonSerializer.Serialize(items.ToList(), JsonOptions);
            var clones = JsonSerializer.Deserialize<List<DownloadItem>>(rawJson, JsonOptions) ?? [];
            foreach (var clone in clones)
            {
                clone.Password = Protect(clone.Password);
                clone.Cookies = Protect(clone.Cookies);
            }
            var finalJson = JsonSerializer.Serialize(clones, JsonOptions);
            await AtomicWriteAsync(_downloadsPath, finalJson).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private static async Task AtomicWriteAsync(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tmpPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tmpPath, content, Encoding.UTF8).ConfigureAwait(false);
        File.Move(tmpPath, targetPath, overwrite: true);
    }

    private byte[] GetOrCreateKey()
    {
        if (_cachedKey is not null) return _cachedKey;
        if (File.Exists(_keyPath))
        {
            var bytes = File.ReadAllBytes(_keyPath);
            if (bytes.Length == 32)
            {
                _cachedKey = bytes;
                return _cachedKey;
            }
        }
        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(_keyPath, key);
        _cachedKey = key;
        return key;
    }

    public string? Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return plaintext;
        if (plaintext.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return plaintext;

        var key = GetOrCreateKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        var combined = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, combined, nonce.Length + tag.Length, cipher.Length);
        return EncryptedPrefix + Convert.ToBase64String(combined);
    }

    public string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return stored;
        if (!stored.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return stored;

        try
        {
            var combined = Convert.FromBase64String(stored[EncryptedPrefix.Length..]);
            if (combined.Length < 28) return null;

            var nonce = combined.AsSpan(0, 12);
            var tag = combined.AsSpan(12, 16);
            var cipher = combined.AsSpan(28);
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(GetOrCreateKey(), 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
    }
}
