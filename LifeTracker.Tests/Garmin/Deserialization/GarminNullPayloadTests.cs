using System.Text.Json;
using LifeTracker.DTOs.Garmin;
using static LifeTracker.Mappers.GarminMapping;

namespace LifeTracker.Tests.Garmin.Deserialization;

/// <summary>
/// Regression tests for Garmin Connect sync payloads where summary values are null such as maxHeartRate/maxStressLevel on days with no recorded peak, 
/// or avgHeartRate when there is no sleep heart rate. Before the DTO fields were nullable, System.Text.Json threw on these and aborted the whole sync range
/// </summary>
public class GarminNullPayloadTests
{
    // Web defaults mirror HttpContent.ReadFromJsonAsync<T>() used by GarminBridgeService.
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    [Fact]
    public void HeartRatePayload_WithNullSummaryFields_DeserializesAndMapsToNulls()
    {
        const string json = """
        {
          "calendarDate": "2026-12-03",
          "startTimestampGMT": "2026-12-03T00:00:00",
          "endTimestampGMT": "2026-12-03T23:59:59",
          "startTimestampLocal": "2026-12-03T01:00:00",
          "endTimestampLocal": "2026-12-04T00:59:59",
          "minHeartRate": null,
          "maxHeartRate": null,
          "restingHeartRate": null,
          "lastSevenDaysAvgRestingHeartRate": null,
          "heartRateValues": [[1787063520000, 62]]
        }
        """;

        var dto = JsonSerializer.Deserialize<DailyHeartRateDTO>(json, Options);

        Assert.NotNull(dto);
        Assert.Null(dto.MinHeartRate);
        Assert.Null(dto.MaxHeartRate);
        Assert.Null(dto.RestingHeartRate);

        // A day with data but a missing summary still keeps its samples.
        var entity = MapToEntity(dto);
        Assert.Null(entity.Min);
        Assert.Null(entity.Max);
        Assert.Null(entity.RestingRate);
        Assert.Single(entity.Samples);
        Assert.Equal(62, entity.Samples[0].BPM);
    }

    [Fact]
    public void StressPayload_WithNullSummaryFields_DeserializesAndMapsToNulls()
    {
        const string json = """
        {
          "calendarDate": "2026-09-21",
          "startTimestampGMT": "2026-09-21T00:00:00",
          "endTimestampGMT": "2026-09-21T23:59:59",
          "startTimestampLocal": "2026-09-21T01:00:00",
          "endTimestampLocal": "2026-09-22T00:59:59",
          "maxStressLevel": null,
          "avgStressLevel": null,
          "stressChartValueOffset": 0,
          "stressChartYAxisOrigin": 0,
          "stressValuesArray": null,
          "bodyBatteryValuesArray": null
        }
        """;

        var dto = JsonSerializer.Deserialize<DailyStressDTO>(json, Options);

        Assert.NotNull(dto);
        Assert.Null(dto.MaxStressLevel);
        Assert.Null(dto.AvgStressLevel);

        var entity = MapToEntity(dto);
        Assert.Null(entity.Max);
        Assert.Null(entity.Average);
    }

    [Fact]
    public void SleepPayload_WithNullDetailFields_DeserializesAndMapsToNulls()
    {
        const string json = """
        {
          "dailySleepDTO": {
            "calendarDate": "2026-09-21",
            "sleepStartTimestampGMT": 1787063520000,
            "sleepEndTimestampGMT": 1787092320000,
            "sleepStartTimestampLocal": 1787067120000,
            "sleepEndTimestampLocal": 1787095920000,
            "sleepTimeSeconds": null,
            "deepSleepSeconds": null,
            "lightSleepSeconds": null,
            "remSleepSeconds": null,
            "awakeSleepSeconds": null,
            "avgHeartRate": null,
            "avgSleepStress": null
          },
          "sleepHeartRate": null
        }
        """;

        var dto = JsonSerializer.Deserialize<SleepResponseDTO>(json, Options);

        Assert.NotNull(dto);
        Assert.Null(dto.DailySleep.AvgHeartRate);
        Assert.Null(dto.DailySleep.AvgSleepStress);

        var entity = MapToEntity(dto);
        Assert.Null(entity.SleepTimeSeconds);
        Assert.Null(entity.DeepSleepSeconds);
        Assert.Null(entity.LightSleepSeconds);
        Assert.Null(entity.RemSleepSeconds);
        Assert.Null(entity.AwakeSleepSeconds);
        Assert.Null(entity.AvgHeartRate);
        Assert.Null(entity.AvgSleepStress);
    }

    [Fact]
    public void HeartRatePayload_WithNumericValues_StillMapsNumbers()
    {
        const string json = """
        {
          "calendarDate": "2026-08-20",
          "startTimestampGMT": "2026-08-20T00:00:00",
          "endTimestampGMT": "2026-08-20T23:59:59",
          "startTimestampLocal": "2026-08-20T01:00:00",
          "endTimestampLocal": "2026-08-21T00:59:59",
          "minHeartRate": 49,
          "maxHeartRate": 138,
          "restingHeartRate": 55,
          "heartRateValues": []
        }
        """;

        var entity = MapToEntity(JsonSerializer.Deserialize<DailyHeartRateDTO>(json, Options)!);

        Assert.Equal(49, entity.Min);
        Assert.Equal(138, entity.Max);
        Assert.Equal(55, entity.RestingRate);
    }
}
