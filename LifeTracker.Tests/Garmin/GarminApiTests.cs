using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LifeTracker.Configuration;
using LifeTracker.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static LifeTracker.Tests.Garmin.GarminTestHelpers;

namespace LifeTracker.Tests.Garmin;

public class GarminApiTests(LifeTrackerApiFactory factory) : IClassFixture<LifeTrackerApiFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateAuthenticatedClient();

    public async Task InitializeAsync()
    {
        // Wipe DB before every test runs to prevent data leakage
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync(); // recreates it fresh after wipe

        // Responses is static, so it outlives the per test class instance 
        // Clearing here keeps each test's bridge setup self contained instead of relying on test execution order.
        BridgeHandler.Responses.Clear();
        BridgeHandler.Failures.Clear();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // TODO add timezone midnight few minute difference tests
    // TODO add json body check tests instead of only checking status code

    [Fact]
    public async Task SyncStress_Returns200()
    {
        var date = new DateOnly(2026, 8, 20);
        
        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);
        
        // mock for external python garmin bridge
        BridgeHandler.Responses[$"stress?date={date:yyyy-MM-dd}"] = 
            new HttpResponseMessage(HttpStatusCode.OK) { 
                Content = CreateJsonContent("stress.json")
            };

        var res = await _client.PostAsync($"/api/garmin/sync/stress?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
    
    [Fact]
    public async Task SyncStress_ValidJSON_Returns200()
    {
        var date = new DateOnly(2026, 9, 4);
        
        // mock for external python bridge health check and stress route
        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);
        BridgeHandler.Responses[$"stress?date={date:yyyy-MM-dd}"] = 
            new HttpResponseMessage(HttpStatusCode.OK) { 
                Content = CreateJsonContent("stress.json")
            };

        var res = await _client.PostAsync($"/api/garmin/sync/stress?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        // check 
        var resBody = await res.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrEmpty(resBody));
        
    }

    #region /sleep
    [Fact]
    public async Task SyncSleep_WithHrv_StoresHrvAndDoesNotCreateHeartRateSamples()
    {
        var date = new DateOnly(2026, 9, 4);

        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);
        BridgeHandler.Responses[$"sleep?date={date:yyyy-MM-dd}"] = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""
            {
              "dailySleepDTO": { "calendarDate": "{{date:yyyy-MM-dd}}", "sleepTimeSeconds": 20000, "avgHeartRate": 56.0 },
              "sleepHeartRate": [ { "startGMT": 1788000000000, "value": 60 } ],
              "hrvData": [ { "startGMT": 1788000300000, "value": 56.0 }, { "startGMT": 1788000600000, "value": 75.0 } ],
              "avgOvernightHrv": 73.0,
              "hrvStatus": "BALANCED"
            }
            """, System.Text.Encoding.UTF8, "application/json")
        };

        var res = await _client.PostAsync($"/api/garmin/sync/sleep?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var hrvRes = await _client.GetAsync($"/api/garmin/hrv?date={date:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, hrvRes.StatusCode);
        var hrvBody = await hrvRes.Content.ReadAsStringAsync();
        Assert.Contains("Balanced", hrvBody);
        Assert.Contains("73", hrvBody);

        // sleep heart rate must not be written, the heart rate sync owns those samples
        var heartRes = await _client.GetAsync($"/api/garmin/heartrate?date={date:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.NoContent, heartRes.StatusCode);
    }

    [Fact]
    public async Task GetDay_WithHrv_IncludesHrvInComposite()
    {
        var date = new DateOnly(2026, 9, 4);

        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);
        BridgeHandler.Responses[$"sleep?date={date:yyyy-MM-dd}"] = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""
            {
              "dailySleepDTO": { "calendarDate": "{{date:yyyy-MM-dd}}", "sleepTimeSeconds": 20000 },
              "hrvData": [ { "startGMT": 1788000300000, "value": 56.0 } ],
              "avgOvernightHrv": 73.0,
              "hrvStatus": "BALANCED"
            }
            """, System.Text.Encoding.UTF8, "application/json")
        };

        var syncRes = await _client.PostAsync($"/api/garmin/sync/sleep?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.OK, syncRes.StatusCode);

        var dayRes = await _client.GetAsync($"/api/garmin/day?date={date:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, dayRes.StatusCode);
        Assert.Contains("\"hrv\"", await dayRes.Content.ReadAsStringAsync());
    }
    #endregion
    
    #region /heartrate
    [Fact]
    public async Task GetHeartRate_ExistingDate_Returns200()
    {
        var date = new DateOnly(2026, 8, 20);
        await SeedHeartRateAsync(factory, date);

        var res = await _client.GetAsync($"/api/garmin/heartrate?date={date:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_NoDateParam_DefaultsToToday_WithExistingData_Returns200()
    {
        var date = GetToday();
        await SeedHeartRateAsync(factory, date);

        var res = await _client.GetAsync($"/api/garmin/heartrate");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_ExistingData_WrongDate_Returns204()
    {
        var date = new DateOnly(2026, 8, 20);
        await SeedHeartRateAsync(factory, date);

        date = date.AddDays(1);
        var res = await _client.GetAsync($"/api/garmin/heartrate?date={date:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_NoDateParam_WithoutData_Returns204()
    {
        var res = await _client.GetAsync("/api/garmin/heartrate");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }


    [Fact]
    public async Task GetHeartRate_MissingDay_Returns204()
    {
        var res = await _client.GetAsync("/api/garmin/heartrate?date=2020-01-01");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_FutureDate_Returns400()
    {
        var res = await _client.GetAsync("/api/garmin/heartrate?date=2099-01-01");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_FaultyDateParam_Returns400()
    {
        var res = await _client.GetAsync("/api/garmin/heartrate?date=aaa");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_ImpossibleDateParam_Returns400()
    {
        // queries non existent february 30th
        var res = await _client.GetAsync("/api/garmin/heartrate?date=2026-02-30");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_13thMonth_Returns400()
    {
        var res = await _client.GetAsync("/api/garmin/heartrate?date=2026-13-13");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task GetHeartRate_WithoutJWT_Returns401()
    {
        var anon = factory.CreateClient();
        var res = await anon.GetAsync("/api/garmin/heartrate");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
    #endregion

    #region /sync/range
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backfill_ReportsProgressAndStopsOnBridgeFailure(bool rateLimited)
    {
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.PostConfigure<GarminSyncOptions>(options =>
            {
                options.MaxRangeDays = 1;
                options.DayDelayMilliseconds = 0;
                options.BackfillCooldownSeconds = 1;
            });
        }));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", JwtTokenGenerator.Generate(TestJWT.Options));
        foreach (var endpoint in new[] { "heartrate", "stress", "sleep" })
        {
            BridgeHandler.Responses[$"{endpoint}?date=2026-08-18"] = new HttpResponseMessage(HttpStatusCode.NoContent);
            BridgeHandler.Responses[$"{endpoint}?date=2026-08-19"] = new HttpResponseMessage(
                rateLimited ? HttpStatusCode.TooManyRequests : HttpStatusCode.NoContent);
        }

        const string url = "/api/garmin/sync/backfill?days=2&end=2026-08-19";
        using var accepted = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.NotNull(accepted.Headers.Location);
        using var duplicate = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var job = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(accepted.Headers.Location, timeout.Token);
            var status = job.GetProperty("status").GetString();
            if (status is "completed" or "failed")
            {
                Assert.Equal(rateLimited ? "failed" : "completed", status);
                Assert.Equal(rateLimited ? 1 : 2, job.GetProperty("empty").GetInt32());
                Assert.Equal(rateLimited ? "2026-08-19" : null, job.GetProperty("nextDate").GetString());
                break;
            }
            await Task.Delay(25, timeout.Token);
        }
    }

    [Fact]
    public async Task SyncRange_NoBridgeData_Returns200WithAllDaysEmpty()
    {
        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);

        // All heart/stress/sleep fetches return empty/204 for both days, so each day maps to a null GarminDay and counts as empty
        string[] endpoints = ["heartrate", "stress", "sleep"];
        foreach (DateOnly date in EnumerateDays(new DateOnly(2026, 8, 18), 2))
            foreach (string endpoint in endpoints)
                BridgeHandler.Responses[$"{endpoint}?date={date:yyyy-MM-dd}"] = new HttpResponseMessage(HttpStatusCode.NoContent);

        var res = await _client.PostAsync("/api/garmin/sync/range?start=2026-08-18&end=2026-08-19", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        string body = await res.Content.ReadAsStringAsync();
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal(0, doc.RootElement.GetProperty("synced").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("empty").GetInt32());
        Assert.Null(doc.RootElement.GetProperty("stoppedAt").GetString());
    }

    [Fact]
    public async Task SyncRange_EndBeforeStart_Returns400()
    {
        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);

        // start date can't be later than end date
        var res = await _client.PostAsync("/api/garmin/sync/range?start=2026-08-19&end=2026-08-18", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task SyncRange_MoreThan31Days_Returns400()
    {
        BridgeHandler.Responses["health"] = new HttpResponseMessage(HttpStatusCode.OK);

        var res = await _client.PostAsync("/api/garmin/sync/range?start=2026-07-01&end=2026-08-01", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    static IEnumerable<DateOnly> EnumerateDays(DateOnly start, int count)
    {
        for (int i = 0; i < count; i++)
            yield return start.AddDays(i);
    }
    #endregion

    #region /sync/heartrate
    [Fact]
    public async Task SyncHeartRate_ValidDate_Returns200()
    {
        var date = new DateOnly(2026, 8, 20);
        MockBridgeHealth();
        MockHeartRate(date, new HttpResponseMessage(HttpStatusCode.OK) { Content = CreateJsonContent("heartrate.json") });

        var res = await _client.PostAsync($"/api/garmin/sync/heartrate?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        // sync returns the mapped entity it stored
        Assert.False(string.IsNullOrEmpty(await res.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task SyncHeartRate_NoDateParam_DefaultsToToday_Returns200()
    {
        // No date param -> filter resolves today from AppClock 
        // mock that exact date so a default date change or missing resolution fails loudly instead of silently passing
        DateOnly today = GetToday();
        MockBridgeHealth();
        MockHeartRate(today, new HttpResponseMessage(HttpStatusCode.OK) { Content = CreateJsonContent("heartrate.json") });

        var res = await _client.PostAsync("/api/garmin/sync/heartrate", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_BridgeNoData_Returns204()
    {
        var date = new DateOnly(2026, 8, 20);
        MockBridgeHealth();
        MockHeartRate(date, new HttpResponseMessage(HttpStatusCode.NoContent));

        var res = await _client.PostAsync($"/api/garmin/sync/heartrate?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_NoDateParam_WithoutData_Returns204()
    {
        DateOnly today = GetToday();
        MockBridgeHealth();
        MockHeartRate(today, new HttpResponseMessage(HttpStatusCode.NoContent));

        var res = await _client.PostAsync("/api/garmin/sync/heartrate", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_MissingDay_Returns204()
    {
        var date = new DateOnly(2020, 1, 1);
        MockBridgeHealth();
        MockHeartRate(date, new HttpResponseMessage(HttpStatusCode.NoContent));

        var res = await _client.PostAsync($"/api/garmin/sync/heartrate?date={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_FutureDate_Returns400()
    {
        // rejected by DateQueryFilter before the bridge is contacted, so no mocks needed
        var res = await _client.PostAsync("/api/garmin/sync/heartrate?date=2099-01-01", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_FaultyDateParam_Returns400()
    {
        var res = await _client.PostAsync("/api/garmin/sync/heartrate?date=aaa", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_ImpossibleDateParam_Returns400()
    {
        // queries non existent february 30th
        var res = await _client.PostAsync("/api/garmin/sync/heartrate?date=2026-02-30", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_13thMonth_Returns400()
    {
        var res = await _client.PostAsync("/api/garmin/sync/heartrate?date=2026-13-13", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_WithoutJWT_Returns401()
    {
        var anon = factory.CreateClient();
        var res = await anon.PostAsync("/api/garmin/sync/heartrate?date=2026-08-20", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_BridgeUnavailable_Returns503()
    {
        // sync routes check bridge health up front (unlike the GET routes)
        MockBridgeHealth(HttpStatusCode.ServiceUnavailable);

        var res = await _client.PostAsync("/api/garmin/sync/heartrate?date=2026-08-20", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
    }

    [Fact]
    public async Task SyncHeartRate_BridgeTimeout_Returns504()
    {
        // HttpClient timeout surfaces as TaskCanceledException with the request token still not cancelled
        MockBridgeHealth();
        BridgeHandler.Failures["heartrate?date=2026-08-20"] =
            new TaskCanceledException("The request timed out.", new TimeoutException());

        var res = await _client.PostAsync("/api/garmin/sync/heartrate?date=2026-08-20", null);
        Assert.Equal(HttpStatusCode.GatewayTimeout, res.StatusCode);
    }

    [Fact]
    public async Task SyncRange_BridgeTimeout_Returns200WithStoppedAt()
    {
        var date = new DateOnly(2026, 8, 20);

        MockBridgeHealth();
        BridgeHandler.Failures[$"heartrate?date={date:yyyy-MM-dd}"] =
            new TaskCanceledException("The request timed out.", new TimeoutException());

        var res = await _client.PostAsync($"/api/garmin/sync/range?start={date:yyyy-MM-dd}&end={date:yyyy-MM-dd}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("stoppedAt", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timed out", body, StringComparison.OrdinalIgnoreCase);
    }

    static void MockBridgeHealth(HttpStatusCode status = HttpStatusCode.OK) =>
        BridgeHandler.Responses["health"] = new HttpResponseMessage(status);

    static void MockHeartRate(DateOnly date, HttpResponseMessage response) =>
        BridgeHandler.Responses[$"heartrate?date={date:yyyy-MM-dd}"] = response;

    DateOnly GetToday()
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppClock>().Today();
    }
    #endregion
}
