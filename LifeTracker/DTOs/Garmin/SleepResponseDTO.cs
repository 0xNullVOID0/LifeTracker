using System.Text.Json.Serialization;

namespace LifeTracker.DTOs.Garmin;

public sealed record SleepResponseDTO
{
    [JsonPropertyName("dailySleepDTO")] public DailySleepDTO DailySleep { get; set; } = new();

    // HRV is only exposed through the sleep payload's hrvData, the heart rate endpoint has no HRV at all
    [JsonPropertyName("hrvData")] public List<HrvSampleDTO>? HrvData { get; set; }

    [JsonPropertyName("avgOvernightHrv")] public double? AvgOvernightHrv { get; set; }

    [JsonPropertyName("hrvStatus")] public string? HrvStatus { get; set; }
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

public sealed record HrvSampleDTO
{
    // HRV values are fractional (like 56.0) so keep the decimal precision
    [JsonPropertyName("value")] public double? Value { get; set; }

    [JsonPropertyName("startGMT")] public long StartGmt { get; set; }
}
