using LifeTracker.DTOs.Garmin;
using LifeTracker.Entities.Garmin;
namespace LifeTracker.Mappers;

public static class GarminMapping
{
    internal static DailyHeartRate MapToEntity(DailyHeartRateDTO dto) => new()
    {
        Date = dto.CalendarDate,
        RestingRate = dto.RestingHeartRate,
        Min = dto.MinHeartRate,
        Max = dto.MaxHeartRate,

        // Convert the raw timestamp/BPM array pairs into HeartRateSample entities with a relation to the DailyHeartRate by date as FK
        Samples = dto.HeartRateValues?.Where(v => v.Length >= 2 && v[0].HasValue && v[1].HasValue)
            .Select(v => new HeartRateSample
            {
                Date = dto.CalendarDate, // foreign Key
                // Garmin heartRateValues timestamps are UTC Unix milliseconds
                Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(v[0]!.Value),
                BPM = (int)v[1]!.Value
            }).ToList() ?? new List<HeartRateSample>()
    };

    internal static DailyStress MapToEntity(DailyStressDTO dto) => new()
    {
        Date = dto.CalendarDate, Average = dto.AvgStressLevel, Max = dto.MaxStressLevel,
    };

    internal static DailyHRV MapToHrv(SleepResponseDTO dto) => new()
    {
        Date = dto.DailySleep.CalendarDate,
        AvgOvernightHrv = dto.AvgOvernightHrv,

        // Parse the bridge's hrvStatus string into its enum, Unknown keeps any value Garmin sends that hasn't been mapped yet 
        // So we never reject valid status and null input stays null
        Status = dto.HrvStatus is null ? null 
            : (Enum.TryParse<HrvStatus>(dto.HrvStatus, ignoreCase: true, out var status) ? status : HrvStatus.Unknown),

        // Skip samples without a value, the bridge emits nulls on gaps just like the heart rate stream
        Samples = dto.HrvData?.Where(v => v.Value.HasValue)
            .Select(v => new HrvSample
            {
                Date = dto.DailySleep.CalendarDate, // foreign Key
                Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(v.StartGmt),
                Value = v.Value!.Value
            }).ToList() ?? []
    };

    internal static DailySleep MapToEntity(SleepResponseDTO dto)
    {
        var d = dto.DailySleep;
        var date = d.CalendarDate;

        return new DailySleep
        {
            Date = date,
            StartGMT = DateTimeOffset.FromUnixTimeMilliseconds(d.SleepStartTimestampGMT),
            EndGMT = DateTimeOffset.FromUnixTimeMilliseconds(d.SleepEndTimestampGMT),
            StartLocal = DateTimeOffset.FromUnixTimeMilliseconds(d.SleepStartTimestampLocal),
            EndLocal = DateTimeOffset.FromUnixTimeMilliseconds(d.SleepEndTimestampLocal),
            SleepTimeSeconds = d.SleepTimeSeconds,
            DeepSleepSeconds = d.DeepSleepSeconds,
            LightSleepSeconds = d.LightSleepSeconds,
            RemSleepSeconds = d.RemSleepSeconds,
            AwakeSleepSeconds = d.AwakeSleepSeconds,
            AvgHeartRate = d.AvgHeartRate is double hr ? (int)hr : null,
            AvgSleepStress = d.AvgSleepStress is double ss ? (int)ss : null,
        };
    }
}
