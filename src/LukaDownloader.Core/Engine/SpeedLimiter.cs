namespace LukaDownloader.Core.Engine;

/// <summary>
/// Thread-safe async token-bucket rate limiter supporting live rate updates.
/// </summary>
public sealed class SpeedLimiter
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _bytesPerSecond;
    private double _availableTokens;
    private long _lastTicks;

    public SpeedLimiter(long bytesPerSecond = 0)
    {
        _bytesPerSecond = Math.Max(0, bytesPerSecond);
        _lastTicks = Environment.TickCount64;
        _availableTokens = _bytesPerSecond;
    }

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set
        {
            var clamped = Math.Max(0, value);
            Interlocked.Exchange(ref _bytesPerSecond, clamped);
        }
    }

    public async Task ThrottleAsync(int byteCount, CancellationToken ct)
    {
        if (byteCount <= 0) return;

        var rate = BytesPerSecond;
        if (rate <= 0) return;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                rate = BytesPerSecond;
                if (rate <= 0) return;

                var now = Environment.TickCount64;
                var elapsedSec = Math.Max(0, now - _lastTicks) / 1000.0;
                _lastTicks = now;

                // Cap burst to 1 second of tokens (minimum 16 KB so small limits don't stall).
                var maxBurst = Math.Max(16 * 1024.0, rate * 0.5);
                _availableTokens = Math.Min(maxBurst, _availableTokens + elapsedSec * rate);

                if (_availableTokens >= byteCount)
                {
                    _availableTokens -= byteCount;
                    return;
                }

                // Allow partial debt when a single read buffer is larger than maxBurst.
                var deficit = byteCount - _availableTokens;
                var waitSec = deficit / rate;
                var waitMs = Math.Clamp((int)Math.Ceiling(waitSec * 1000.0), 5, 500);

                if (byteCount > maxBurst)
                {
                    _availableTokens -= byteCount;
                    if (waitMs > 0)
                        await Task.Delay(waitMs, ct).ConfigureAwait(false);
                    return;
                }

                await Task.Delay(waitMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public static async Task ThrottleDualAsync(int byteCount, SpeedLimiter? globalLimiter, SpeedLimiter? itemLimiter, CancellationToken ct)
    {
        if (globalLimiter is not null && globalLimiter.BytesPerSecond > 0)
            await globalLimiter.ThrottleAsync(byteCount, ct).ConfigureAwait(false);
        if (itemLimiter is not null && itemLimiter.BytesPerSecond > 0)
            await itemLimiter.ThrottleAsync(byteCount, ct).ConfigureAwait(false);
    }
}
