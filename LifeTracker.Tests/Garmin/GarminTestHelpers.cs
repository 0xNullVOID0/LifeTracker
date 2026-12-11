using System.Text;
using LifeTracker.Configuration;
using LifeTracker.Entities.Garmin;
using LifeTracker.Infrastructure;
using LifeTracker.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LifeTracker.Tests.Garmin;

public static class GarminTestHelpers
{
    // Single construction point for the service so adding a constructor dependency only touches this helper
    public static GarminBridgeService CreateService(AppDbContext db, AppClock? clock = null) =>
        new(new HttpClient { BaseAddress = new Uri("http://127.0.0.1/") }, db,
            NullLogger<GarminBridgeService>.Instance,
            Options.Create(new GarminSyncOptions()),
            clock ?? new AppClock(TimeProvider.System, Options.Create(new TimeOptions())));

    public static async Task SeedHeartRateAsync(LifeTrackerApiFactory factory, DateOnly date, int resting = 60)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.DailyHeartRates.Add(new DailyHeartRate
        {
            Date = date,
            RestingRate = resting,
            Min = resting - 5,
            Max = resting + 20,
            Samples =
            [
                new HeartRateSample
                {
                    Date = date, Timestamp = date.ToDateTime(TimeOnly.MinValue), BPM = resting, Sleeping = false
                }
            ]
        });
        await db.SaveChangesAsync();
    }
    
    public static StringContent CreateJsonContent(string file, string folder = "Garmin/JSON")
    {
        var jsonPath = Path.Combine([AppContext.BaseDirectory, folder, file]);
        var jsonContent = File.ReadAllText(jsonPath);
    
        return new StringContent(jsonContent, Encoding.UTF8, "application/json");
    }
}
