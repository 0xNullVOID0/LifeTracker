using LifeTracker.Configuration;
using Microsoft.Extensions.Options;

namespace LifeTracker.Services;

internal sealed class ReceiptScanRateLimiter(TimeProvider clock, IOptions<ReceiptScanOptions> options)
{
    private readonly int _hourlyLimit = options.Value.HourlyLimit;
    private readonly int _dailyLimit = options.Value.DailyLimit;
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private readonly List<long> _admitted = new(options.Value.DailyLimit);
    private readonly Lock _lock = new();

    public TimeSpan TryAcquire()
    {
        lock (_lock)
        {
            var now = clock.GetTimestamp();
            _admitted.RemoveAll(timestamp => clock.GetElapsedTime(timestamp, now) >= Day);

            var retryAfter = _admitted.Count >= _hourlyLimit ? Hour - clock.GetElapsedTime(_admitted[^_hourlyLimit], now) : TimeSpan.Zero;
            if (_admitted.Count >= _dailyLimit)
            {
                var dailyWait = Day - clock.GetElapsedTime(_admitted[0], now);
                if (dailyWait > retryAfter)
                    retryAfter = dailyWait;
            }

            if (retryAfter > TimeSpan.Zero)
                return retryAfter;

            _admitted.Add(now);
            return TimeSpan.Zero;
        }
    }
}
