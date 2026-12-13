using LifeTracker.Entities.Garmin;using LifeTracker.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static LifeTracker.Tests.Garmin.GarminTestHelpers;

namespace LifeTracker.Tests.Garmin.Persistence;

public class GarminDaysPersistenceTests
{
    static AppDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new AppDbContext(options);
    }

    [Fact]
    public async Task GetAllGarminDays_ReturnsDaysWhereHeartOrStressExists()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var d1 = new DateOnly(2026, 8, 18);
        var d2 = new DateOnly(2026, 8, 19);

        db.DailyHeartRates.Add(new DailyHeartRate { Date = d1, RestingRate = 55 });
        db.DailyStresses.Add(new DailyStress { Date = d2, Average = 25 });
        await db.SaveChangesAsync();

        var days = await service.GetAllGarminDays();

        Assert.Equal(2, days.Count);

        // newest first
        Assert.Equal(d2, days[0].Date);
        Assert.Null(days[0].HeartRate);
        Assert.NotNull(days[0].Stress);
        Assert.Equal(d1, days[1].Date);
        Assert.NotNull(days[1].HeartRate);
        Assert.Null(days[1].Stress);
    }

    [Fact]
    public async Task GetAllGarminDays_IncludesOvernightDaysWithoutHeartOrStress()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var dSleepOnly = new DateOnly(2026, 8, 18);
        var dBoth = new DateOnly(2026, 8, 19);
        var dHrvOnly = new DateOnly(2026, 8, 17);

        db.DailySleeps.Add(new DailySleep { Date = dSleepOnly, SleepTimeSeconds = 1000 });
        db.DailyHeartRates.Add(new DailyHeartRate { Date = dBoth, RestingRate = 55 });
        db.DailyStresses.Add(new DailyStress { Date = dBoth, Average = 25 });
        db.DailyHRVs.Add(new DailyHRV { Date = dHrvOnly, AvgOvernightHrv = 65 });
        await db.SaveChangesAsync();

        var days = await service.GetAllGarminDays();

        Assert.Equal(new[] { dBoth, dSleepOnly, dHrvOnly }, days.Select(day => day.Date));
        Assert.NotNull(days[1].Sleep);
        Assert.Equal(65, days[2].Hrv?.AvgOvernightHrv);
    }

    [Fact]
    public async Task GetAllGarminDays_IncludesSleepAndHrvWhenPresent()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var date = new DateOnly(2026, 8, 18);
        db.DailySleeps.Add(new DailySleep { Date = date, SleepTimeSeconds = 20000 });
        db.DailyHRVs.Add(new DailyHRV
        {
            Date = date, AvgOvernightHrv = 73, Status = HrvStatus.Balanced,
            Samples = [new HrvSample { Date = date, Timestamp = new DateTimeOffset(2026, 8, 18, 3, 0, 0, TimeSpan.Zero), Value = 71 }],
        });
        await db.SaveChangesAsync();

        var days = await service.GetAllGarminDays();

        Assert.Single(days);

        var day = days[0];
        Assert.NotNull(day.Sleep);
        Assert.Equal(20000, day.Sleep.SleepTimeSeconds);
        Assert.NotNull(day.Hrv);
        Assert.Equal(73, day.Hrv.AvgOvernightHrv);
        Assert.Equal(HrvStatus.Balanced, day.Hrv.Status);
        Assert.Equal(71, Assert.Single(day.Hrv.Samples).Value);
    }

    [Fact]
    public async Task GetAllGarminDays_DateRangeFiltersInclusive()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var d1 = new DateOnly(2026, 8, 17);
        var d2 = new DateOnly(2026, 8, 18);
        var d3 = new DateOnly(2026, 8, 19);

        db.DailyHeartRates.Add(new DailyHeartRate { Date = d1, RestingRate = 55 });
        db.DailyHeartRates.Add(new DailyHeartRate { Date = d2, RestingRate = 56 });
        db.DailyHeartRates.Add(new DailyHeartRate { Date = d3, RestingRate = 57 });
        await db.SaveChangesAsync();

        var days = await service.GetAllGarminDays(new DateOnly(2026, 8, 18), new DateOnly(2026, 8, 18));

        Assert.Single(days);
        Assert.Equal(d2, days[0].Date);
    }

    [Fact]
    public async Task GetAllGarminDays_OneSidedRangeLeavesOtherSideUnbounded()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var d1 = new DateOnly(2026, 8, 17);
        var d2 = new DateOnly(2026, 8, 18);

        db.DailyHeartRates.Add(new DailyHeartRate { Date = d1, RestingRate = 55 });
        db.DailyHeartRates.Add(new DailyHeartRate { Date = d2, RestingRate = 56 });
        await db.SaveChangesAsync();

        var startOnly = await service.GetAllGarminDays(new DateOnly(2026, 8, 18), null);
        Assert.Single(startOnly);
        Assert.Equal(d2, startOnly[0].Date);

        var endOnly = await service.GetAllGarminDays(null, new DateOnly(2026, 8, 17));
        Assert.Single(endOnly);
        Assert.Equal(d1, endOnly[0].Date);
    }

    [Fact]
    public async Task GetAllGarminDays_ReturnsNewestFirst()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var d1 = new DateOnly(2026, 8, 18);
        var d2 = new DateOnly(2026, 8, 19);
        var d3 = new DateOnly(2026, 8, 20);

        db.DailyHeartRates.Add(new DailyHeartRate { Date = d1, RestingRate = 55 });
        db.DailyHeartRates.Add(new DailyHeartRate { Date = d2, RestingRate = 56 });
        db.DailyHeartRates.Add(new DailyHeartRate { Date = d3, RestingRate = 57 });
        await db.SaveChangesAsync();

        var days = await service.GetAllGarminDays();

        Assert.Equal([d3, d2, d1], days.Select(d => d.Date).ToList());
    }

    [Fact]
    public async Task GetAllGarminDays_WhenNothingSaved_ReturnsEmpty()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var days = await service.GetAllGarminDays();
        Assert.Empty(days);
    }

    [Fact]
    public async Task GetAllDataByDay_ReturnsCompositeWithAllAvailableData()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var date = new DateOnly(2026, 8, 18);
        db.DailyHeartRates.Add(new DailyHeartRate { Date = date, RestingRate = 55 });
        db.DailyStresses.Add(new DailyStress { Date = date, Average = 25 });
        db.DailySleeps.Add(new DailySleep { Date = date, SleepTimeSeconds = 20000 });
        db.DailyHRVs.Add(new DailyHRV { Date = date, AvgOvernightHrv = 73, Status = HrvStatus.Balanced });
        await db.SaveChangesAsync();

        var day = await service.GetAllDataByDay(date);

        Assert.NotNull(day);
        Assert.Equal(date, day.Date);
        Assert.NotNull(day.HeartRate);
        Assert.NotNull(day.Stress);
        Assert.NotNull(day.Sleep);
        Assert.NotNull(day.Hrv);
    }

    [Fact]
    public async Task GetAllDataByDay_ReturnsNullWhenNothingStored()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var day = await service.GetAllDataByDay(new DateOnly(2020, 1, 1));
        Assert.Null(day);
    }
}
