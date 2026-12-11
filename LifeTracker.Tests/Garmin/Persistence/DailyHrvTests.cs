using LifeTracker.Entities.Garmin;
using LifeTracker.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LifeTracker.Tests.Garmin.Persistence;

public class DailyHrvTests
{
    static AppDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new AppDbContext(options);
    }

    static GarminBridgeService CreateService(AppDbContext db) =>
        new(new HttpClient { BaseAddress = new Uri("http://127.0.0.1/") }, db,
            NullLogger<GarminBridgeService>.Instance, Microsoft.Extensions.Options.Options.Create(new LifeTracker.Configuration.GarminSyncOptions()));

    static DailyHRV Hrv(DateOnly date, double avg, params double[] values) => new()
    {
        Date = date,
        AvgOvernightHrv = avg,
        Status = "BALANCED",
        Samples = values.Select((v, i) => new HrvSample
        {
            Date = date,
            Timestamp = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddMinutes(5 * (i + 1)),
            Value = v
        }).ToList()
    };

    [Fact]
    public async Task SaveDailyHrv_TwiceSameDate_UpdatesRowAndReplacesSamples()
    {
        await using var db = CreateDb();
        var service = CreateService(db);
        var date = new DateOnly(2026, 12, 7);

        await service.SaveDailyHrv(Hrv(date, 70, 56, 75, 77));
        await service.SaveDailyHrv(Hrv(date, 73, 53, 106));

        var rows = await db.DailyHRVs.Include(d => d.Samples).ToListAsync();
        Assert.Single(rows);
        Assert.Equal(73, rows[0].AvgOvernightHrv);
        Assert.Equal(2, rows[0].Samples.Count);
        Assert.Equal(106, rows[0].Samples.Max(s => s.Value));
    }

    [Fact]
    public async Task GetHrvByDay_WhenMissing_ReturnsNull()
    {
        await using var db = CreateDb();
        var service = CreateService(db);

        var result = await service.GetHrvByDay(new DateOnly(2020, 1, 1));

        Assert.Null(result);
    }

    [Fact]
    public async Task GetHrvByDay_WhenSaved_ReturnsRowWithSamples()
    {
        await using var db = CreateDb();
        var service = CreateService(db);
        var date = new DateOnly(2026, 12, 7);

        await service.SaveDailyHrv(Hrv(date, 73, 53, 106));

        var result = await service.GetHrvByDay(date);

        Assert.NotNull(result);
        Assert.Equal(73, result.AvgOvernightHrv);
        Assert.Equal("BALANCED", result.Status);
        Assert.Equal(2, result.Samples.Count);
    }
}
