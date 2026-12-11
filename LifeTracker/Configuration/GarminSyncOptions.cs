namespace LifeTracker.Configuration;

public sealed class GarminSyncOptions
{
    public const string Section = "RateLimiting:GarminSync";
    
    // Default of 400ms to prevent spamming requests and possible rate limiting of unofficial Garmin API
    public int DayDelayMilliseconds { get; set; } = 400;
    // Set max sync to a month for similar reasons and also to prevent syncs that could take minutes to finish
    public int MaxRangeDays { get; set; } = 31;
}
