namespace LifeTracker.Configuration;

public sealed class GarminSyncOptions
{
    public const string Section = "RateLimiting:GarminSync";
    public int DayDelayMilliseconds { get; set; } = 400;
    public int MaxRangeDays { get; set; } = 31;
}
