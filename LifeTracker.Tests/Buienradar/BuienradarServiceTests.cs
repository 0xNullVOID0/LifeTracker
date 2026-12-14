using System.Net.Http.Json;
using LifeTracker.Configuration;
using LifeTracker.Infrastructure;
using LifeTracker.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LifeTracker.Tests.Buienradar;

public class BuienradarServiceTests
{
    [Theory]
    [InlineData(6278, 6278)]
    [InlineData(6260, 6260)]
    [InlineData(9999, null)]
    public async Task SyncStationMeasurement_UsesConfiguredStationId(int stationId, int? expectedId)
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(dbOptions);
        using var http = new HttpClient(new StationFeed()) { BaseAddress = new Uri("https://buienradar.test/") };
        var clock = new AppClock(TimeProvider.System, Options.Create(new TimeOptions()));
        var service = new BuienradarService(http, db, clock, Options.Create(new BuienradarOptions { StationId = stationId }));

        var station = await service.SyncStationMeasurement();

        Assert.Equal(expectedId, station?.StationID);
        Assert.Equal(expectedId, (await db.BuienradarStationMeasurements.SingleOrDefaultAsync())?.StationID);
    }

    private sealed class StationFeed : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage
            {
                Content = JsonContent.Create(new
                {
                    actual = new
                    {
                        stationmeasurements = new[]
                        {
                            new { stationid = 6278, stationname = "Heino", timestamp = "2026-12-14T12:00:00" },
                            new { stationid = 6260, stationname = "De Bilt", timestamp = "2026-12-14T12:00:00" }
                        }
                    }
                })
            });
    }
}
