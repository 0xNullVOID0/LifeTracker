using System.Text.Json.Serialization;

namespace LifeTracker.DTOs.Garmin;

public sealed record SleepResponseDTO
{
    [JsonPropertyName("dailySleepDTO")] public DailySleepDTO DailySleep { get; set; } = new();

    [JsonPropertyName("sleepHeartRate")] public List<GarminTimeSampleDTO>? SleepHeartRate { get; set; }
}

public sealed record DailySleepDTO
{
    [JsonPropertyName("calendarDate")] public DateOnly CalendarDate { get; set; }
    
    [JsonPropertyName("sleepStartTimestampGMT")] 
    public long SleepStartTimestampGMT { get; set; }
    
    [JsonPropertyName("sleepEndTimestampGMT")] 
    public long SleepEndTimestampGMT { get; set; }
    
    [JsonPropertyName("sleepStartTimestampLocal")] 
    public long SleepStartTimestampLocal { get; set; }
    
    [JsonPropertyName("sleepEndTimestampLocal")] 
    public long SleepEndTimestampLocal { get; set; }

    // Garmin sends nulls for missing values, so no avgHeartRate when no sleep heart rate recorded
    [JsonPropertyName("sleepTimeSeconds")] 
    public int? SleepTimeSeconds { get; set; }

    [JsonPropertyName("deepSleepSeconds")] 
    public int? DeepSleepSeconds { get; set; }

    [JsonPropertyName("lightSleepSeconds")]
    public int? LightSleepSeconds { get; set; }

    [JsonPropertyName("remSleepSeconds")] 
    public int? RemSleepSeconds { get; set; }

    [JsonPropertyName("awakeSleepSeconds")]
    public int? AwakeSleepSeconds { get; set; }

    [JsonPropertyName("avgHeartRate")] 
    public double? AvgHeartRate { get; set; }

    [JsonPropertyName("avgSleepStress")] 
    public double? AvgSleepStress { get; set; }
}

public sealed record GarminTimeSampleDTO
{
    // Garmin omits heart rate readings on gaps, the bridge then emits a null value so make nullable to prevent errors
    [JsonPropertyName("value")] public int? Value { get; set; }

    [JsonPropertyName("startGMT")] public long StartGmt { get; set; }
}
