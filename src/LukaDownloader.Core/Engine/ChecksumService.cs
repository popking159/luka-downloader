using System.Security.Cryptography;

namespace LukaDownloader.Core.Engine;

public record ChecksumVerificationResult(string Algorithm, string ComputedHash, string? ExpectedHash, bool? IsMatch);

public static class ChecksumService
{
    public static readonly string[] SupportedAlgorithms = ["MD5", "SHA1", "SHA256", "SHA512"];

    public static async Task<string> ComputeAsync(
        string filePath,
        string algorithm,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        using var hasher = CreateAlgorithm(algorithm);
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
        var total = Math.Max(1L, stream.Length);
        var buffer = new byte[1024 * 128];
        long readTotal = 0;

        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            hasher.TransformBlock(buffer, 0, read, null, 0);
            readTotal += read;
            progress?.Report((double)readTotal / total * 100.0);
        }

        hasher.TransformFinalBlock([], 0, 0);
        progress?.Report(100.0);
        return Convert.ToHexString(hasher.Hash ?? []).ToLowerInvariant();
    }

    public static async Task<ChecksumVerificationResult> VerifyAsync(
        string filePath,
        string algorithm,
        string? expectedHash,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var computed = await ComputeAsync(filePath, algorithm, progress, ct).ConfigureAwait(false);
        var normalizedExpected = string.IsNullOrWhiteSpace(expectedHash)
            ? null
            : expectedHash.Trim().Replace(" ", "").Replace("-", "").ToLowerInvariant();

        bool? isMatch = normalizedExpected is null
            ? null
            : string.Equals(computed, normalizedExpected, StringComparison.OrdinalIgnoreCase);

        return new ChecksumVerificationResult(algorithm.ToUpperInvariant(), computed, normalizedExpected, isMatch);
    }

    private static HashAlgorithm CreateAlgorithm(string algorithm) => algorithm.ToUpperInvariant().Replace("-", "") switch
    {
        "MD5" => MD5.Create(),
        "SHA1" => SHA1.Create(),
        "SHA256" => SHA256.Create(),
        "SHA512" => SHA512.Create(),
        _ => throw new NotSupportedException($"Unsupported checksum algorithm: {algorithm}")
    };
}
