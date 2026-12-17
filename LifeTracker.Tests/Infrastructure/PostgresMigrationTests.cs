using LifeTracker.Configuration;
using LifeTracker.Entities.Buienradar;
using LifeTracker.Entities.ESP32;
using LifeTracker.Infrastructure;
using LifeTracker.Services.Assistant;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace LifeTracker.Tests.Infrastructure;

[Trait("Category", "PostgreSQL")]
public class PostgresMigrationTests
{
    // Runs only where a disposable PostgreSQL is reachable, locally the variable stays unset and the test skips with a reason 
    // In CI the workflow always provides it, so a missing variable there is a broken gate and must fail instead of silently passing as skipped
    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIFETRACKER_PG_TEST_CONNECTION")))
                return;

            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CI")))
                throw new InvalidOperationException("CI is set but LIFETRACKER_PG_TEST_CONNECTION is missing, The PostgreSQL test would be skipped, which reports green without touching the database.");

            Skip = "Set LIFETRACKER_PG_TEST_CONNECTION to a disposable PostgreSQL database to run this test.";
        }
    }

    [PostgresFact]
    public async Task MigrateAsync_And_LocalToUtcTimestamptz_WorkAgainstRealPostgres18()
    {
        var baseConn = Environment.GetEnvironmentVariable("LIFETRACKER_PG_TEST_CONNECTION")!;
        var tempDbName = "lifetracker_migtest_" + Guid.NewGuid().ToString("N");
        var builder = new NpgsqlConnectionStringBuilder(baseConn) { Database = tempDbName };

        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);

        try
        {
            await db.Database.MigrateAsync();

            var clock = new AppClock(TimeProvider.System, Options.Create(new TimeOptions { ZoneID = "Europe/Amsterdam" }));
            var localSummer = new DateTime(2026, 7, 15, 14, 30, 0, DateTimeKind.Unspecified);
            var utcTimestamp = clock.LocalToUtc(localSummer);

            db.BuienradarStationMeasurements.Add(new BuienradarStationMeasurement
            {
                StationID = 6278,
                StationName = "Meetstation Heino",
                Timestamp = utcTimestamp,
                Temperature = 21.5f,
                Humidity = 60f
            });
            await db.SaveChangesAsync();

            var saved = await db.BuienradarStationMeasurements.AsNoTracking().SingleAsync();
            Assert.Equal(TimeSpan.Zero, saved.Timestamp.Offset);
            Assert.Equal(new DateTime(2026, 7, 15, 12, 30, 0, DateTimeKind.Utc), saved.Timestamp.UtcDateTime);

            var health = await new DbHealthCheck(db).CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Healthy, health.Status);

            var ventStart = clock.LocalToUtc(new DateTime(2026, 7, 15, 14, 0, 0, DateTimeKind.Unspecified));
            db.RoomClimateMeasurements.AddRange(
                new RoomClimateMeasurement { Timestamp = ventStart, CO2 = 2000, Temperature = 22.0f, Humidity = 55f },
                new RoomClimateMeasurement { Timestamp = ventStart.AddMinutes(5), CO2 = 1500, Temperature = 20.8f, Humidity = 53f },
                new RoomClimateMeasurement { Timestamp = ventStart.AddMinutes(10), CO2 = 900, Temperature = 19.6f, Humidity = 51f },
                new RoomClimateMeasurement { Timestamp = ventStart.AddMinutes(15), CO2 = 700, Temperature = 19.0f, Humidity = 50f });
            await db.SaveChangesAsync();

            var summaries = await DailySummaryService.ReadLocalClimateAsync(
                db, clock, new DateOnly(2026, 7, 15), new DateOnly(2026, 7, 15), CancellationToken.None);
            var dayStats = Assert.Single(summaries.Climates).Value;
            Assert.Equal(2000, dayStats.MaxCo2);
            Assert.Equal(1, dayStats.VentilationCount);
            Assert.NotNull(dayStats.Events);
            Assert.Contains(dayStats.Events, e => e.Contains("14:00-14:15 vent:", StringComparison.Ordinal));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
