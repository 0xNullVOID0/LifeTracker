using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LifeTracker.Entities.Assistant;
using LifeTracker.Entities.Buienradar;
using LifeTracker.Entities.Garmin;
using LifeTracker.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LifeTracker.Services.Assistant;

public sealed record DailySummaryContext(DateOnly Start, DateOnly End, string RangeRollup, IReadOnlyList<DailySummaryEntry> Days,
    bool ProductionClimateUnavailable = false, string? ClimateSource = null);

public sealed record DailySummaryEntry(DateOnly Date, string Content);

public sealed class DailySummaryService(AppDbContext context, AppClock clock, ProductionClimateClient productionClimate)
{
    public async Task<DateOnly?> GetOldestDateAsync(CancellationToken cancellationToken)
    {
        var today = clock.Today();
        var garmin = await context.DailyHeartRates.Select(row => row.Date)
            .Concat(context.DailyStresses.Select(row => row.Date))
            .Concat(context.DailySleeps.Select(row => row.Date))
            .Concat(context.DailyHRVs.Select(row => row.Date))
            .Where(date => date <= today).OrderBy(date => date).Select(date => (DateOnly?)date)
            .FirstOrDefaultAsync(cancellationToken);
        var climate = productionClimate.Enabled
            ? (await productionClimate.ReadOldestDateAsync(cancellationToken))?.OldestDate
            : await ReadOldestClimateDateAsync(context, clock, cancellationToken);
        return climate is not null && climate <= today && (garmin is null || climate < garmin) ? climate : garmin;
    }

    internal static async Task<DateOnly?> ReadOldestClimateDateAsync(AppDbContext context, AppClock clock,
        CancellationToken cancellationToken)
    {
        var end = clock.StartOfLocalDay(clock.Today().AddDays(1));
        var indoor = await context.RoomClimateMeasurements.Where(row => row.Timestamp < end)
            .OrderBy(row => row.Timestamp).Select(row => (DateTimeOffset?)row.Timestamp).FirstOrDefaultAsync(cancellationToken);
        var outdoor = await context.BuienradarStationMeasurements.Where(row => row.Timestamp < end)
            .OrderBy(row => row.Timestamp).Select(row => (DateTimeOffset?)row.Timestamp).FirstOrDefaultAsync(cancellationToken);
        var oldest = outdoor is not null && (indoor is null || outdoor < indoor) ? outdoor : indoor;
        return oldest is { } timestamp ? clock.ToLocalDate(timestamp) : null;
    }

    public async Task<DailySummaryContext> GetContextAsync(DateOnly start, DateOnly end, CancellationToken cancellationToken = default)
    {
        var today = clock.Today();
        var hybrid = productionClimate.Enabled;
        var cachedPast = hybrid ? new HashSet<DateOnly>() : (await context.DailySummaries
            .Where(s => s.Date >= start && s.Date <= end && s.Date < today)
            .Select(s => s.Date).ToListAsync(cancellationToken)).ToHashSet();

        var hearts = await context.DailyHeartRates.AsNoTracking()
            .Where(x => x.Date >= start && x.Date <= end)
            .ToDictionaryAsync(x => x.Date, cancellationToken);
        var stresses = await context.DailyStresses.AsNoTracking()
            .Where(x => x.Date >= start && x.Date <= end)
            .ToDictionaryAsync(x => x.Date, cancellationToken);
        var sleeps = await context.DailySleeps.AsNoTracking()
            .Where(x => x.Date >= start && x.Date <= end)
            .ToDictionaryAsync(x => x.Date, cancellationToken);
        var hrvs = await context.DailyHRVs.AsNoTracking()
            .Where(x => x.Date >= start && x.Date <= end)
            .ToDictionaryAsync(x => x.Date, cancellationToken);

        var climateSummaries = hybrid ? await productionClimate.ReadAsync(start, end, cancellationToken)
            : await ReadLocalClimateAsync(context, clock, start, end, cancellationToken);
        var climateByDate = climateSummaries?.Climates ?? [];
        var weatherByDate = climateSummaries?.Weathers ?? [];

        var entries = new List<DailySummaryEntry>();
        var toPersist = new List<DailySummary>();

        for (var d = start; d <= end; d = d.AddDays(1))
        {
            hearts.TryGetValue(d, out var hr);
            stresses.TryGetValue(d, out var stress);
            sleeps.TryGetValue(d, out var sleep);
            hrvs.TryGetValue(d, out var hrv);
            climateByDate.TryGetValue(d, out var climate);
            weatherByDate.TryGetValue(d, out var weather);

            var hasAny = hr is not null || stress is not null || sleep is not null || hrv is not null || climate is not null || weather is not null;
            if (!hasAny)
                continue;

            var content = FormatDaySummary(d, hr, stress, sleep, hrv, climate, weather);
            entries.Add(new DailySummaryEntry(d, content));

            if (!hybrid && d < today && !cachedPast.Contains(d))
            {
                toPersist.Add(new DailySummary
                {
                    Date = d,
                    Content = content,
                    ContentHash = ComputeHash(content)
                });
            }
        }

        if (toPersist.Count > 0)
        {
            context.DailySummaries.AddRange(toPersist);
            await context.SaveChangesAsync(cancellationToken);
        }

        var rollup = BuildRangeRollup(start, end, hearts, stresses, sleeps, hrvs, climateByDate, weatherByDate);
        if (climateSummaries is null)
            rollup += "\n- Production RoomClimate and Buienradar data are unavailable for this request.";
        return new DailySummaryContext(start, end, rollup, entries, climateSummaries is null,
            hybrid ? climateSummaries is null ? null : "prod" : "local");
    }

    internal static async Task<ClimateSummaries> ReadLocalClimateAsync(AppDbContext context, AppClock clock,
        DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var utcStart = clock.StartOfLocalDay(start);
        var utcEnd = clock.StartOfLocalDay(end.AddDays(1));

        var climateRows = await context.RoomClimateMeasurements.AsNoTracking()
            .Where(m => m.Timestamp >= utcStart && m.Timestamp < utcEnd)
            .Select(m => new { m.Timestamp, m.CO2, m.Temperature, m.Humidity })
            .ToListAsync(cancellationToken);

        var climateByDate = climateRows
            .GroupBy(m => clock.ToLocalDate(m.Timestamp))
            .ToDictionary(
                g => g.Key,
                g => new ClimateDayStats(
                    g.Average(x => x.CO2),
                    g.Max(x => x.CO2),
                    g.Min(x => x.Temperature),
                    g.Average(x => x.Temperature),
                    g.Max(x => x.Temperature),
                    g.Average(x => x.Humidity)));

        var weatherRows = await context.BuienradarStationMeasurements.AsNoTracking()
            .Where(w => w.Timestamp >= utcStart && w.Timestamp < utcEnd)
            .ToListAsync(cancellationToken);

        var weatherByDate = weatherRows
            .GroupBy(w => clock.ToLocalDate(w.Timestamp))
            .ToDictionary(g => g.Key, BuildWeatherStats);
        return new ClimateSummaries(climateByDate, weatherByDate);
    }

    private static WeatherDayStats BuildWeatherStats(IGrouping<DateOnly, BuienradarStationMeasurement> group)
    {
        var temps = group.Select(x => (double)x.Temperature).ToList();
        var hums = group.Select(x => (double)x.Humidity).ToList();
        var maxRain24 = group.Where(x => x.RainFallLast24Hour.HasValue).Select(x => (double)x.RainFallLast24Hour!.Value).DefaultIfEmpty().Max();
        var hasRain = group.Any(x => x.RainFallLast24Hour.HasValue);
        var maxWind = group.Where(x => x.Windspeed.HasValue).Select(x => (double)x.Windspeed!.Value).DefaultIfEmpty().Max();
        var hasWind = group.Any(x => x.Windspeed.HasValue);
        return new WeatherDayStats(temps.Min(), temps.Average(), temps.Max(), hums.Average(),
            hasRain ? maxRain24 : null, hasWind ? maxWind : null, MostCommon(group.Select(x => x.WeatherDescription)),
            group.Max(x => x.RainFallLastHour), group.Max(x => x.Precipitation), group.Max(x => x.SunPower),
            group.Average(x => x.AirPressure), MostCommon(group.Select(x => x.WindDirection)));

        static string? MostCommon(IEnumerable<string?> values) => values.Where(s => !string.IsNullOrWhiteSpace(s))
            .GroupBy(s => s).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault();
    }

    internal static string FormatDaySummary(DateOnly date, DailyHeartRate? hr, DailyStress? stress,
        DailySleep? sleep, DailyHRV? hrv, ClimateDayStats? climate, WeatherDayStats? weather)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Date {date:yyyy-MM-dd}: ");

        var parts = new List<string>();

        if (hr is not null)
        {
            var hrParts = new List<string>();
            if (hr.RestingRate.HasValue) hrParts.Add($"resting {hr.RestingRate} bpm");
            if (hr.Min.HasValue) hrParts.Add($"min {hr.Min} bpm");
            if (hr.Max.HasValue) hrParts.Add($"max {hr.Max} bpm");
            if (hrParts.Count > 0) parts.Add($"HR({string.Join(", ", hrParts)})");
        }

        if (stress is not null)
        {
            var sParts = new List<string>();
            if (stress.Average.HasValue) sParts.Add($"avg {stress.Average}");
            if (stress.Max.HasValue) sParts.Add($"max {stress.Max}");
            if (sParts.Count > 0) parts.Add($"Stress({string.Join(", ", sParts)})");
        }

        if (sleep is not null)
        {
            var slParts = new List<string>();
            if (sleep.SleepTimeSeconds.HasValue) slParts.Add($"total {FormatDuration(sleep.SleepTimeSeconds.Value)}");
            if (sleep.DeepSleepSeconds.HasValue) slParts.Add($"deep {FormatDuration(sleep.DeepSleepSeconds.Value)}");
            if (sleep.RemSleepSeconds.HasValue) slParts.Add($"REM {FormatDuration(sleep.RemSleepSeconds.Value)}");
            if (sleep.LightSleepSeconds.HasValue) slParts.Add($"light {FormatDuration(sleep.LightSleepSeconds.Value)}");
            if (sleep.AwakeSleepSeconds.HasValue) slParts.Add($"awake {FormatDuration(sleep.AwakeSleepSeconds.Value)}");
            if (slParts.Count > 0) parts.Add($"Sleep({string.Join(", ", slParts)})");
        }
        else if (hr is not null || stress is not null)
        {
            parts.Add("Sleep(missing)");
        }

        if (hrv is not null && (hrv.AvgOvernightHrv.HasValue || hrv.Status.HasValue))
        {
            var hrvParts = new List<string>();
            if (hrv.AvgOvernightHrv.HasValue) hrvParts.Add(string.Create(CultureInfo.InvariantCulture, $"avg {hrv.AvgOvernightHrv.Value:F1} ms"));
            if (hrv.Status.HasValue) hrvParts.Add($"status {hrv.Status.Value}");
            parts.Add($"HRV({string.Join(", ", hrvParts)})");
        }
        else if (hr is not null || stress is not null)
        {
            parts.Add("HRV(missing)");
        }

        if (climate is not null)
        {
            parts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"RoomClimate(CO2 avg {climate.AvgCo2:F0} ppm, peak {climate.MaxCo2} ppm, temp {climate.MinTemp:F1}-{climate.MaxTemp:F1} C avg {climate.AvgTemp:F1} C, humidity avg {climate.AvgHumidity:F0}%)"));
        }

        if (weather is not null)
        {
            var wParts = new List<string>
            {
                string.Create(CultureInfo.InvariantCulture, $"temp {weather.MinTemp:F1}-{weather.MaxTemp:F1} C avg {weather.AvgTemp:F1} C"),
                string.Create(CultureInfo.InvariantCulture, $"humidity avg {weather.AvgHumidity:F0}%")
            };
            if (weather.MaxRain24h.HasValue) wParts.Add(string.Create(CultureInfo.InvariantCulture, $"rain24h max {weather.MaxRain24h.Value:F1} mm"));
            if (weather.MaxRain1h.HasValue) wParts.Add(string.Create(CultureInfo.InvariantCulture, $"rain1h max {weather.MaxRain1h.Value:F1} mm"));
            if (weather.MaxPrecipitation.HasValue) wParts.Add(string.Create(CultureInfo.InvariantCulture, $"precipitation rate max {weather.MaxPrecipitation.Value:F1} mm/h"));
            if (weather.MaxWind.HasValue) wParts.Add(string.Create(CultureInfo.InvariantCulture, $"wind max {weather.MaxWind.Value:F1} m/s"));
            if (weather.WindDirection is not null) wParts.Add($"most reported wind direction {weather.WindDirection}");
            if (weather.AvgAirPressure.HasValue) wParts.Add(string.Create(CultureInfo.InvariantCulture, $"air pressure avg {weather.AvgAirPressure.Value:F1} hPa"));
            if (weather.MaxSunPower.HasValue) wParts.Add(string.Create(CultureInfo.InvariantCulture, $"solar irradiance max {weather.MaxSunPower.Value:F0} W/m^2"));
            if (!string.IsNullOrWhiteSpace(weather.Description)) wParts.Add(weather.Description);
            parts.Add($"Outdoor({string.Join(", ", wParts)})");
        }

        sb.Append(string.Join("; ", parts));
        return sb.ToString();
    }

    private static string BuildRangeRollup(DateOnly start, DateOnly end, Dictionary<DateOnly, DailyHeartRate> hearts,
        Dictionary<DateOnly, DailyStress> stresses, Dictionary<DateOnly, DailySleep> sleeps, Dictionary<DateOnly, DailyHRV> hrvs,
        Dictionary<DateOnly, ClimateDayStats> climates, Dictionary<DateOnly, WeatherDayStats> weathers)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Range Rollup ({start:yyyy-MM-dd} to {end:yyyy-MM-dd}):");
        var overlap = climates.Keys.Count(weathers.ContainsKey);
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Climate coverage: indoor RoomClimate {climates.Count} days, outdoor Buienradar {weathers.Count} days, both {overlap} days.");

        var sleepSecs = sleeps.Where(kv => kv.Value.SleepTimeSeconds.HasValue)
            .Select(kv => (kv.Key, Val: kv.Value.SleepTimeSeconds!.Value)).ToList();
        if (sleepSecs.Count > 0)
        {
            var avg = (int)Math.Round(sleepSecs.Average(x => x.Val));
            var min = sleepSecs.MinBy(x => x.Val);
            var max = sleepSecs.MaxBy(x => x.Val);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Sleep: avg {FormatDuration(avg)}, shortest {FormatDuration(min.Val)} ({min.Key:yyyy-MM-dd}), longest {FormatDuration(max.Val)} ({max.Key:yyyy-MM-dd})");
        }

        var hrvVals = hrvs.Where(kv => kv.Value.AvgOvernightHrv.HasValue)
            .Select(kv => (kv.Key, Val: kv.Value.AvgOvernightHrv!.Value)).ToList();
        if (hrvVals.Count > 0)
        {
            var min = hrvVals.MinBy(x => x.Val);
            var max = hrvVals.MaxBy(x => x.Val);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Overnight HRV: avg {hrvVals.Average(x => x.Val):F1} ms, lowest {min.Val:F1} ms ({min.Key:yyyy-MM-dd}), highest {max.Val:F1} ms ({max.Key:yyyy-MM-dd})");
        }

        var rhrVals = hearts.Where(kv => kv.Value.RestingRate.HasValue)
            .Select(kv => (kv.Key, Val: kv.Value.RestingRate!.Value)).ToList();
        if (rhrVals.Count > 0)
        {
            var min = rhrVals.MinBy(x => x.Val);
            var max = rhrVals.MaxBy(x => x.Val);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Resting HR: avg {rhrVals.Average(x => x.Val):F1} bpm, lowest {min.Val} bpm ({min.Key:yyyy-MM-dd}), highest {max.Val} bpm ({max.Key:yyyy-MM-dd})");
        }

        var stressMax = stresses.Where(kv => kv.Value.Max.HasValue)
            .Select(kv => (kv.Key, Val: kv.Value.Max!.Value)).ToList();
        if (stressMax.Count > 0)
        {
            var peak = stressMax.MaxBy(x => x.Val);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Stress: peak max {peak.Val} ({peak.Key:yyyy-MM-dd})");
        }

        if (climates.Count > 0)
        {
            var peakCo2 = climates.MaxBy(kv => kv.Value.MaxCo2);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- RoomClimate: avg CO2 {climates.Average(kv => kv.Value.AvgCo2):F0} ppm, peak CO2 {peakCo2.Value.MaxCo2} ppm ({peakCo2.Key:yyyy-MM-dd}), avg temp {climates.Average(kv => kv.Value.AvgTemp):F1} C, avg humidity {climates.Average(kv => kv.Value.AvgHumidity):F0}%");
        }

        if (weathers.Count > 0)
        {
            var rainiest = weathers.Where(kv => kv.Value.MaxRain24h.HasValue).OrderByDescending(kv => kv.Value.MaxRain24h).FirstOrDefault();
            var rainNote = rainiest.Value is not null
                ? string.Create(CultureInfo.InvariantCulture, $", wettest {rainiest.Value.MaxRain24h!.Value:F1} mm ({rainiest.Key:yyyy-MM-dd})")
                : "";
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Outdoor Buienradar: avg temp {weathers.Average(kv => kv.Value.AvgTemp):F1} C, avg humidity {weathers.Average(kv => kv.Value.AvgHumidity):F0}%{rainNote}");
        }

        return sb.ToString().TrimEnd();
    }

    internal static string FormatDuration(int totalSeconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
        return $"{(int)ts.TotalHours}h{ts.Minutes:D2}m";
    }

    private static string ComputeHash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    internal sealed record ClimateDayStats(double AvgCo2, int MaxCo2, double MinTemp, 
        double AvgTemp, double MaxTemp, double AvgHumidity);

    internal sealed record WeatherDayStats(double MinTemp, double AvgTemp, double MaxTemp, 
        double AvgHumidity, double? MaxRain24h, double? MaxWind, string? Description, double? MaxRain1h = null,
        double? MaxPrecipitation = null, double? MaxSunPower = null, double? AvgAirPressure = null, string? WindDirection = null);
}
