using System.Net;
using System.Text.Json;
using LifeTracker.Configuration;
using LifeTracker.DTOs.Garmin;
using LifeTracker.Entities;
using LifeTracker.Entities.Garmin;
using LifeTracker.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using static LifeTracker.Mappers.GarminMapping;

namespace LifeTracker.Services;

public partial class GarminBridgeService(
    HttpClient httpclient,
    AppDbContext context,
    ILogger<GarminBridgeService> logger,
    IOptions<GarminSyncOptions> syncOptions,
    AppClock clock)
{
    private readonly GarminSyncOptions _sync = syncOptions.Value;    
    #region Getters

    public async Task<DailyHeartRate?> GetHeartRateByDay(DateOnly date) =>
        await context.DailyHeartRates.AsNoTracking().Include(d => d.Samples).FirstOrDefaultAsync(d => d.Date == date);

    public async Task<DailyStress?> GetStressByDay(DateOnly date) =>
        await context.DailyStresses.AsNoTracking().FirstOrDefaultAsync(d => d.Date == date);

    public async Task<DailySleep?> GetSleepByDay(DateOnly date) =>
        await context.DailySleeps.AsNoTracking().FirstOrDefaultAsync(d => d.Date == date);

    public async Task<DailyHRV?> GetHrvByDay(DateOnly date) =>
        await context.DailyHRVs.AsNoTracking().Include(d => d.Samples).AsSplitQuery().FirstOrDefaultAsync(d => d.Date == date);

    public async Task<object?> GarminBridgeHealthCheck() =>
        await httpclient.GetFromJsonAsync<object?>("health");


    // Gets all Garmin data from DB by date
    public async Task<GarminDay?> GetAllDataByDay(DateOnly date)
    {
        DailyHeartRate? heart = await GetHeartRateByDay(date);
        DailyStress? stress = await GetStressByDay(date);
        DailySleep? sleep = await GetSleepByDay(date);
        DailyHRV? hrv = await GetHrvByDay(date);

        if (heart is null && stress is null && sleep is null && hrv is null)
            return null;

        return new GarminDay(date, heart, stress, sleep, hrv);
    }

    // Gets stored Garmin days with optional date range
    // Filtering happens in SQL so only the requested rows and their samples are read (was fetched all and filtered in .NET before) 
    public async Task<IReadOnlyList<GarminDay>> GetAllGarminDays(DateOnly? start = null, DateOnly? end = null, CancellationToken cancellationToken = default)
    {
        IQueryable<DailyHeartRate> heartQuery = context.DailyHeartRates.AsNoTracking()
            .Include(d => d.Samples).AsSplitQuery();
        IQueryable<DailyStress> stressQuery = context.DailyStresses.AsNoTracking();
        IQueryable<DailySleep> sleepQuery = context.DailySleeps.AsNoTracking();
        IQueryable<DailyHRV> hrvQuery = context.DailyHRVs.AsNoTracking().Include(d => d.Samples).AsSplitQuery();

        heartQuery = InDateRange(heartQuery, start, end);
        stressQuery = InDateRange(stressQuery, start, end);
        sleepQuery = InDateRange(sleepQuery, start, end);
        hrvQuery = InDateRange(hrvQuery, start, end);

        List<DailyHeartRate> heartRates = await heartQuery.ToListAsync(cancellationToken);
        List<DailyStress> stresses = await stressQuery.ToListAsync(cancellationToken);
        List<DailySleep> sleeps = await sleepQuery.ToListAsync(cancellationToken);
        List<DailyHRV> HRVs = await hrvQuery.ToListAsync(cancellationToken);

        // index records by date for fast lookup and combining
        var heartByDate = heartRates.ToDictionary(x => x.Date);
        var stressByDate = stresses.ToDictionary(x => x.Date);
        var sleepByDate = sleeps.ToDictionary(x => x.Date);
        var hrvByDate = HRVs.ToDictionary(x => x.Date);

        // get all possible dates across the entities, newest to oldest
        var dates = heartByDate.Keys.Union(stressByDate.Keys).Union(sleepByDate.Keys).OrderByDescending(d => d);

        List<GarminDay> days = [];
        foreach (var date in dates)
        {
            heartByDate.TryGetValue(date, out var heart);
            stressByDate.TryGetValue(date, out var stress);
            sleepByDate.TryGetValue(date, out var sleep);
            hrvByDate.TryGetValue(date, out var hrv);

            // skip entries where both heart and stress are null, sleep can be nullable so its not required
            if (heart is null && stress is null)
                continue;

            days.Add(new GarminDay(date, heart, stress, sleep, hrv));
        }

        return days;
    }

    // Each range is applied independently, a one sided range leaves the other side unbounded
    private static IQueryable<T> InDateRange<T>(IQueryable<T> query, DateOnly? start, DateOnly? end) where T : GarminEntity
    {
        if (start is { } from) query = query.Where(d => d.Date >= from);
        if (end is { } to) query = query.Where(d => d.Date <= to);
        return query;
    }
    
    public async Task<AwakeWindow?> CalcAwakeWindow(DateOnly date)
    {
        DailySleep? subsequentSleep = await GetSleepByDay(date);
        if (subsequentSleep is null)
            return null;

        // TODO test and handle multiple sleeps on the same date such as going to bed after midnight and then going to bed the next time at 23:00. garmin counts them as naps under same sleep date i think
    
        // Find the preceding sleep session using the subsequent sleep's start time
        DailySleep? priorSleep = await context.DailySleeps.Where(prior => prior.EndGMT < subsequentSleep.StartGMT)
            .OrderByDescending(s => s.EndGMT)
            .FirstOrDefaultAsync();
        
        if (priorSleep is null)
            return null;

        return new AwakeWindow(priorSleep, subsequentSleep);
    }

    #endregion

    #region Bridge & Sync

    public async Task<bool> IsBridgeAvailable()
    {
        try
        {
            using var response = await httpclient.GetAsync("health");
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    // TODO turn into background task since it is a long duration function
    // Function for syncing larger stretches of Garmin data such as for a first time setup
    // Cancellation is honoured between days and during each bridge/DB call, a cancelled request stops the backfill with OperationCanceledException
    public async Task<BackfillResult> SyncRecentDays(int days = 14, CancellationToken cancellationToken = default)
    {
        // cap backfill to 1 month to prevent overloading the Garmin API and getting rate limited. TODO add slower background task later for syncing long term profile data
        days = Math.Clamp(days, 1, _sync.MaxRangeDays);
        DateOnly today = clock.Today();
        return await SyncDateRange(today.AddDays(-(days - 1)), today, cancellationToken);
    }

    // Syncs a specific date range through the bridge into the database
    // Both dates are optional and defaults to today. Omitted end defaults to the start date, omitted start defaults to the end date,
    public async Task<BackfillResult> SyncDateRange(DateOnly? start = null, DateOnly? end = null, CancellationToken cancellationToken = default)
    {
        DateOnly today = clock.Today();
        if (start is null && end is null)
            start = today;

        start ??= end!.Value; // only end given, sync that single day
        end ??= start;        // only start given, sync that single day

        DateOnly rangeStart = start!.Value, rangeEnd = end!.Value;

        if (rangeEnd < rangeStart)
            throw new ArgumentException($"End date ({rangeEnd:yyyy-MM-dd}) must not be before start date ({rangeStart:yyyy-MM-dd}).");
        if (rangeEnd > today)
            throw new ArgumentException($"Cannot sync future data. The most recent syncable date is today ({today:yyyy-MM-dd}).");
        if ((rangeEnd.ToDateTime(TimeOnly.MinValue) - rangeStart.ToDateTime(TimeOnly.MinValue)).Days + 1 > _sync.MaxRangeDays)
            throw new ArgumentException($"Ranges are limited to {_sync.MaxRangeDays} days at a time to prevent rate limiting by the Garmin API.");

        int synced = 0, empty = 0;

        // Loop from oldest to newest for most organic data entry and prevent possible conflicts as best as possible
        for (DateOnly date = rangeStart; date <= rangeEnd; date = date.AddDays(1))
        {
            try
            {
                GarminDay? day = await SyncAllDataByDay(date, cancellationToken);
                if (day is null) empty++;
                else synced++;
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning(ex, "Range sync stopped at {Date}", date);
                return new BackfillResult(synced, empty, StoppedAt: date, Error: ex.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Client cancelled or disconnected, the days already synced are kept
                logger.LogInformation("Range sync cancelled at {Date} after {Synced} synced and {Empty} empty days", date, synced, empty);
                throw;
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // HttpClient timeout (not a client disconnect), stop the range like a bridge error but keep the synced days
                logger.LogWarning(ex, "Range sync stopped at {Date} because the bridge request timed out", date);
                return new BackfillResult(synced, empty, StoppedAt: date, Error: "Garmin Connect Bridge request timed out.");
            }

            await Task.Delay(_sync.DayDelayMilliseconds, cancellationToken); // delay to prevent hard spamming the official Garmin API and get rate limited
        }

        return new BackfillResult(synced, empty, StoppedAt: null, Error: null);
    }

    public sealed record BackfillResult(int Synced, int Empty, DateOnly? StoppedAt, string? Error);

    // TODO add polly
    // Helper function for all sync functions
    private async Task<T?> FetchFromBridgeAsync<T>(string endpoint, DateOnly date, CancellationToken cancellationToken)
    {
        string url = $"{endpoint}?date={date:yyyy-MM-dd}";
        using var response = await httpclient.GetAsync(url, cancellationToken); // fetch request with data(could be empty) from Python Garmin Bridge API
        
        if (response.StatusCode is HttpStatusCode.NoContent) // 204 empty
            return default;

        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string? detail = TryReadFastApiDetail(body);
            string message = "";
            if (!string.IsNullOrWhiteSpace(detail))
                message += $"{detail}";
            throw new HttpRequestException(message);
        }

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken); // deserialize the response's body to type T
    }

    private static string? TryReadFastApiDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? detail.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Syncs all Garmin data from the official API via the python GarminConnect bridge and upserts into DB
    public async Task<GarminDay?> SyncAllDataByDay(DateOnly date, CancellationToken cancellationToken = default)
    {
        DailyHeartRate? heart = await SyncHeartRateByDay(date, cancellationToken);
        DailyStress? stress = await SyncStressLevelByDay(date, cancellationToken);
        DailySleep? sleep = await SyncSleepByDay(date, cancellationToken);

        // HRV arrives in the sleep payload, read it back so the returned day reflects what was stored
        DailyHRV? hrv = await GetHrvByDay(date);

        if (heart is null && stress is null && sleep is null && hrv is null)
            return null;

        return new GarminDay(date, heart, stress, sleep, hrv);
    }


    // TODO refactor reducing repeated code?
    public async Task<DailyHeartRate?> SyncHeartRateByDay(DateOnly date, CancellationToken cancellationToken = default)
    {
        var heartDTO = await FetchFromBridgeAsync<DailyHeartRateDTO>("heartrate", date, cancellationToken);
        if (heartDTO is null)
            return null;

        DailyHeartRate dailyHeart = MapToEntity(heartDTO);
        await SaveDailyHeartRate(dailyHeart, cancellationToken);
        return dailyHeart;
    }

    public async Task<DailyStress?> SyncStressLevelByDay(DateOnly date, CancellationToken cancellationToken = default)
    {
        var stressDTO = await FetchFromBridgeAsync<DailyStressDTO>("stress", date, cancellationToken);
        if (stressDTO is null)
            return null;

        DailyStress dailyStress = MapToEntity(stressDTO);
        await SaveDailyStress(dailyStress, cancellationToken);
        return dailyStress;
    }

    public async Task<DailySleep?> SyncSleepByDay(DateOnly date, CancellationToken cancellationToken = default)
    {
        var sleepDTO = await FetchFromBridgeAsync<SleepResponseDTO>("sleep", date, cancellationToken);
        if (sleepDTO is null)
            return null;

        DailySleep dailySleep = MapToEntity(sleepDTO);
        await SaveDailySleep(dailySleep, cancellationToken);

        // HRV is only exposed through the sleep payload, save it when Garmin included any
        if (sleepDTO.HrvData is { Count: > 0 } || sleepDTO.AvgOvernightHrv is not null)
            await SaveDailyHrv(MapToHrv(sleepDTO), cancellationToken);

        return dailySleep;
    }

    #endregion
}
