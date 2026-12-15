using System.Globalization;
using System.Text;
using LifeTracker.Entities.Buienradar;
using LifeTracker.Entities.Garmin;
using LifeTracker.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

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
        var hybrid = productionClimate.Enabled;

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

            entries.Add(new DailySummaryEntry(d, FormatDaySummary(d, hr, stress, sleep, hrv, climate, weather)));
        }

        var rollup = BuildRangeRollup(start, end, hearts, stresses, sleeps, hrvs, climateByDate, weatherByDate);
        if (climateSummaries is null)
            rollup += "\n- Production RoomClimate and Buienradar data are unavailable for this request.";
        return new DailySummaryContext(start, end, rollup, entries, climateSummaries is null,
            hybrid ? climateSummaries is null ? null : "prod" : "local");
    }

    private const string DailyClimateSql = """
        SELECT (m."Timestamp" AT TIME ZONE @zoneId)::date AS "LocalDate",
               avg(m."CO2")::double precision            AS "AvgCo2",
               max(m."CO2")                              AS "MaxCo2",
               min(m."Temperature")::double precision    AS "MinTemp",
               avg(m."Temperature")::double precision    AS "AvgTemp",
               max(m."Temperature")::double precision    AS "MaxTemp",
               avg(m."Humidity")::double precision       AS "AvgHumidity"
        FROM "RoomClimateMeasurements" AS m
        WHERE m."Timestamp" >= @utcStart AND m."Timestamp" < @utcEnd
        GROUP BY 1
        ORDER BY 1
        """;

    private const string FiveMinBucketsSql = """
        SELECT date_trunc('hour', m."Timestamp")
                 + floor(extract(minute FROM m."Timestamp") / 5) * interval '5 minutes' AS "TimestampUtc",
               avg(m."CO2")::double precision         AS "AvgCo2",
               avg(m."Temperature")::double precision AS "AvgTemp",
               avg(m."Humidity")::double precision    AS "AvgHumidity"
        FROM "RoomClimateMeasurements" AS m
        WHERE m."Timestamp" >= @utcStart AND m."Timestamp" < @utcEnd
        GROUP BY 1
        ORDER BY 1
        """;

    private sealed class DailyClimateRow
    {
        public DateOnly LocalDate { get; set; }
        public double AvgCo2 { get; set; }
        public int MaxCo2 { get; set; }
        public double MinTemp { get; set; }
        public double AvgTemp { get; set; }
        public double MaxTemp { get; set; }
        public double AvgHumidity { get; set; }
    }

    internal static async Task<ClimateSummaries> ReadLocalClimateAsync(AppDbContext context, AppClock clock,
        DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var utcStart = clock.StartOfLocalDay(start);
        var utcEnd = clock.StartOfLocalDay(end.AddDays(1));

        Dictionary<DateOnly, ClimateDayStats> climateByDate;

        if (context.Database.IsRelational())
        {
            var dailyRows = await context.Database.SqlQueryRaw<DailyClimateRow>(DailyClimateSql,
                new NpgsqlParameter("zoneId", clock.ZoneId),
                new NpgsqlParameter("utcStart", utcStart),
                new NpgsqlParameter("utcEnd", utcEnd)).ToListAsync(cancellationToken);

            var buckets = await context.Database.SqlQueryRaw<ClimateBucket>(FiveMinBucketsSql,
                new NpgsqlParameter("utcStart", utcStart),
                new NpgsqlParameter("utcEnd", utcEnd)).ToListAsync(cancellationToken);

            var eventsByDate = ClimateEventDetector.Detect(buckets, clock);
            climateByDate = dailyRows.ToDictionary(
                r => r.LocalDate,
                r => BuildStats(r.AvgCo2, r.MaxCo2, r.MinTemp, r.AvgTemp, r.MaxTemp, r.AvgHumidity, eventsByDate.GetValueOrDefault(r.LocalDate)));
        }
        else
        {
            var climateRows = await context.RoomClimateMeasurements.AsNoTracking()
                .Where(m => m.Timestamp >= utcStart && m.Timestamp < utcEnd)
                .Select(m => new { m.Timestamp, m.CO2, m.Temperature, m.Humidity })
                .ToListAsync(cancellationToken);

            var buckets = climateRows
                .GroupBy(m => new DateTimeOffset(
                    m.Timestamp.Year, m.Timestamp.Month, m.Timestamp.Day,
                    m.Timestamp.Hour, m.Timestamp.Minute / 5 * 5, 0, TimeSpan.Zero))
                .OrderBy(g => g.Key)
                .Select(g => new ClimateBucket(
                    g.Key,
                    g.Average(x => x.CO2),
                    g.Average(x => x.Temperature),
                    g.Average(x => x.Humidity)))
                .ToList();

            var eventsByDate = ClimateEventDetector.Detect(buckets, clock);
            climateByDate = climateRows
                .GroupBy(m => clock.ToLocalDate(m.Timestamp))
                .ToDictionary(
                    g => g.Key,
                    g => BuildStats(
                        g.Average(x => x.CO2),
                        g.Max(x => x.CO2),
                        g.Min(x => x.Temperature),
                        g.Average(x => x.Temperature),
                        g.Max(x => x.Temperature),
                        g.Average(x => x.Humidity),
                        eventsByDate.GetValueOrDefault(g.Key)));
        }

        var weatherRows = await context.BuienradarStationMeasurements.AsNoTracking()
            .Where(w => w.Timestamp >= utcStart && w.Timestamp < utcEnd)
            .ToListAsync(cancellationToken);

        var weatherByDate = weatherRows
            .GroupBy(w => clock.ToLocalDate(w.Timestamp))
            .ToDictionary(g => g.Key, BuildWeatherStats);
        return new ClimateSummaries(climateByDate, weatherByDate);

        static ClimateDayStats BuildStats(double avgCo2, int maxCo2, double minTemp, double avgTemp, double maxTemp,
            double avgHumidity, List<ClimateEvent>? events)
        {
            var summaries = events is { Count: > 0 } ? events.Select(e => e.Summary).ToList() : null;
            var ventEvents = events?.Where(e => e.Kind == "vent").ToList();
            var ventCount = ventEvents?.Count ?? 0;
            var maxDrop = ventEvents is { Count: > 0 } ? ventEvents.Max(e => e.Co2Drop) : null;
            return new ClimateDayStats(avgCo2, maxCo2, minTemp, avgTemp, maxTemp, avgHumidity, summaries, ventCount, maxDrop);
        }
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

            if (climate.Events is { Count: > 0 })
                parts.Add($"Events({string.Join("; ", climate.Events)})");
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

            var totalVent = climates.Sum(kv => kv.Value.VentilationCount);
            if (totalVent > 0)
            {
                var ventDays = climates.Count(kv => kv.Value.VentilationCount > 0);
                var biggest = climates.Where(kv => kv.Value.MaxCo2Drop.HasValue).MaxBy(kv => kv.Value.MaxCo2Drop!.Value);
                sb.AppendLine(CultureInfo.InvariantCulture, $"- Ventilation events: {totalVent} across {ventDays} days (largest CO2 drop -{biggest.Value.MaxCo2Drop} ppm on {biggest.Key:yyyy-MM-dd})");
            }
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

    internal sealed record ClimateDayStats(double AvgCo2, int MaxCo2, double MinTemp,
        double AvgTemp, double MaxTemp, double AvgHumidity, IReadOnlyList<string>? Events = null,
        int VentilationCount = 0, int? MaxCo2Drop = null);

    internal sealed record WeatherDayStats(double MinTemp, double AvgTemp, double MaxTemp, 
        double AvgHumidity, double? MaxRain24h, double? MaxWind, string? Description, double? MaxRain1h = null,
        double? MaxPrecipitation = null, double? MaxSunPower = null, double? AvgAirPressure = null, string? WindDirection = null);
}
