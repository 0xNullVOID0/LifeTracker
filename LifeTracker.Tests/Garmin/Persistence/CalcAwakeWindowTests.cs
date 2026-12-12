using LifeTracker.Entities.Garmin;
using LifeTracker.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static LifeTracker.Tests.Garmin.GarminTestHelpers;

namespace LifeTracker.Tests.Garmin.Persistence;

public class CalcAwakeWindowTests
{
    static AppDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new AppDbContext(options);
    }

    static DailySleep Sleep(DateOnly date, DateTimeOffset startGMT, DateTimeOffset endGMT, DateTimeOffset startLocal, DateTimeOffset endLocal) => new()
    {
        Date = date,
        StartGMT = startGMT,
        EndGMT = endGMT,
        StartLocal = startLocal,
        EndLocal = endLocal,
    };

    [Fact]
    public async Task CalcAwakeWindow_ReturnsNull_WhenSubsequentSleepMissing()
    {
        await using var db = CreateDb();
        var service = CreateService(db);
        var result = await service.CalcAwakeWindow(new DateOnly(2026, 8, 18));

        Assert.Null(result);
    }

    [Fact]
    public async Task CalcAwakeWindow_ReturnsNull_WhenNoPriorSleepEndsBeforeSubsequentStart()
    {
        await using var db = CreateDb();
        var service = CreateService(db);
        var date = new DateOnly(2026, 8, 18);

        // subsequent sleep starts 22:00 GMT on 18th, prior sleep ends 23:00 GMT on 18th (after start) -> no valid prior
        db.DailySleeps.Add(Sleep(date,
            startGMT: new DateTimeOffset(2026, 8, 18, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 19, 6, 0, 0, TimeSpan.Zero),
            startLocal: new DateTimeOffset(2026, 8, 18, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 19, 6, 0, 0, TimeSpan.Zero)));

        db.DailySleeps.Add(Sleep(new DateOnly(2026, 8, 17),
            startGMT: new DateTimeOffset(2026, 8, 17, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 18, 23, 0, 0, TimeSpan.Zero), // ends AFTER subsequent starts at 22:00
            startLocal: new DateTimeOffset(2026, 8, 17, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 18, 23, 0, 0, TimeSpan.Zero)));
        await db.SaveChangesAsync();

        var result = await service.CalcAwakeWindow(date);

        Assert.Null(result);
    }

    [Fact]
    public async Task CalcAwakeWindow_ReturnsAwakeWindow_WhenPriorAndSubsequentExist()
    {
        await using var db = CreateDb();
        var service = CreateService(db);
        var date = new DateOnly(2026, 8, 18);

        // prior sleep ends 06:00 GMT on 18th; subsequent sleep starts 22:00 GMT on 18th
        var prior = Sleep(new DateOnly(2026, 8, 17),
            startGMT: new DateTimeOffset(2026, 8, 17, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 18, 6, 0, 0, TimeSpan.Zero),
            startLocal: new DateTimeOffset(2026, 8, 17, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 18, 6, 0, 0, TimeSpan.Zero));

        var subsequent = Sleep(date,
            startGMT: new DateTimeOffset(2026, 8, 18, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 19, 6, 0, 0, TimeSpan.Zero),
            startLocal: new DateTimeOffset(2026, 8, 18, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 19, 6, 0, 0, TimeSpan.Zero));

        db.DailySleeps.Add(prior);
        db.DailySleeps.Add(subsequent);
        await db.SaveChangesAsync();

        var result = await service.CalcAwakeWindow(date);

        Assert.NotNull(result);
        Assert.Equal(prior.Date, result.PriorSleepID);
        Assert.Equal(subsequent.Date, result.SubsequentSleepID);
        Assert.Equal(prior.EndLocal, result.StartLocal);
        Assert.Equal(subsequent.StartLocal, result.EndLocal);
        Assert.Equal(subsequent.StartLocal - prior.EndLocal, result.Duration);
        Assert.Equal(TimeSpan.FromHours(16), result.Duration);
    }

    [Fact]
    public async Task CalcAwakeWindow_PicksMostRecentPriorSleepEndingBeforeSubsequentStart()
    {
        await using var db = CreateDb();
        var service = CreateService(db);
        var date = new DateOnly(2026, 8, 18);

        // two priors ending before subsequent start; should pick the one ending latest
        var earlyPrior = Sleep(new DateOnly(2026, 8, 16),
            startGMT: new DateTimeOffset(2026, 8, 16, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 17, 6, 0, 0, TimeSpan.Zero),
            startLocal: new DateTimeOffset(2026, 8, 16, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 17, 6, 0, 0, TimeSpan.Zero));

        var latePrior = Sleep(new DateOnly(2026, 8, 17),
            startGMT: new DateTimeOffset(2026, 8, 17, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 18, 6, 0, 0, TimeSpan.Zero),
            startLocal: new DateTimeOffset(2026, 8, 17, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 18, 6, 0, 0, TimeSpan.Zero));
            
        var subsequent = Sleep(date,
            startGMT: new DateTimeOffset(2026, 8, 18, 22, 0, 0, TimeSpan.Zero),
            endGMT: new DateTimeOffset(2026, 8, 19, 6, 0, 0, TimeSpan.Zero),
            startLocal: new DateTimeOffset(2026, 8, 18, 22, 0, 0, TimeSpan.Zero),
            endLocal: new DateTimeOffset(2026, 8, 19, 6, 0, 0, TimeSpan.Zero));

        db.DailySleeps.Add(earlyPrior);
        db.DailySleeps.Add(latePrior);
        db.DailySleeps.Add(subsequent);
        await db.SaveChangesAsync();

        var result = await service.CalcAwakeWindow(date);

        Assert.NotNull(result);
        Assert.Equal(latePrior.Date, result.PriorSleepID);
        Assert.Equal(latePrior.EndLocal, result.StartLocal);
    }
}
