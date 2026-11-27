namespace LifeTracker.Services;

internal sealed class ReceiptScanRateLimiter(TimeProvider clock)
{
    // TODO add to config
    private const int HourlyLimit = 3;
    private const int DailyLimit = 15;
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private readonly List<long> _admitted = new(DailyLimit);
    private readonly Lock _lock = new();

    public TimeSpan TryAcquire()
    {
        lock (_lock)
        {
            var now = clock.GetTimestamp();
            _admitted.RemoveAll(timestamp => clock.GetElapsedTime(timestamp, now) >= Day);

            var retryAfter = _admitted.Count >= HourlyLimit ? Hour - clock.GetElapsedTime(_admitted[^HourlyLimit], now) : TimeSpan.Zero;
            if (_admitted.Count >= DailyLimit)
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
