using LifeTracker.DTOs.Garmin;
using LifeTracker.Entities.Garmin;
using static LifeTracker.Mappers.GarminMapping;

namespace LifeTracker.Tests.Garmin.Mappers;

public class DailyHrvMappingTests
{
    [Fact]
    public void MapToHrv_CopiesAggregatesAndSamples()
    {
        var dto = new SleepResponseDTO
        {
            DailySleep = new DailySleepDTO { CalendarDate = new DateOnly(2026, 12, 7) },
            AvgOvernightHrv = 73.0,
            HrvStatus = "BALANCED",
            HrvData =
            [
                new HrvSampleDTO { StartGmt = 1796613579000, Value = 56.0 },
                new HrvSampleDTO { StartGmt = 1796613879000, Value = 75.0 }
            ]
        };

        var entity = MapToHrv(dto);

        Assert.Equal(new DateOnly(2026, 12, 7), entity.Date);
        Assert.Equal(73.0, entity.AvgOvernightHrv);
        Assert.Equal(HrvStatus.Balanced, entity.Status);
        Assert.Equal(2, entity.Samples.Count);
        Assert.Equal(56.0, entity.Samples[0].Value);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1796613579000), entity.Samples[0].Timestamp);
        Assert.All(entity.Samples, s => Assert.Equal(new DateOnly(2026, 12, 7), s.Date));
    }

    [Fact]
    public void MapToHrv_SkipsNullValues()
    {
        var dto = new SleepResponseDTO
        {
            DailySleep = new DailySleepDTO { CalendarDate = new DateOnly(2026, 12, 7) },
            HrvData =
            [
                new HrvSampleDTO { StartGmt = 1796613579000, Value = null },
                new HrvSampleDTO { StartGmt = 1796613879000, Value = 75.0 }
            ]
        };

        var entity = MapToHrv(dto);

        Assert.Single(entity.Samples);
        Assert.Equal(75.0, entity.Samples[0].Value);
    }

    [Fact]
    public void MapToHrv_WithoutHrvData_ReturnsEmptySamples()
    {
        var dto = new SleepResponseDTO
        {
            DailySleep = new DailySleepDTO { CalendarDate = new DateOnly(2026, 12, 7) }
        };

        var entity = MapToHrv(dto);

        Assert.Empty(entity.Samples);
        Assert.Null(entity.AvgOvernightHrv);
        Assert.Null(entity.Status);
    }
}
