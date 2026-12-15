using System.Globalization;
using LifeTracker.Infrastructure;

namespace LifeTracker.Services.Assistant;

internal sealed record ClimateBucket(DateTimeOffset TimestampUtc, double AvgCo2, double AvgTemp, double AvgHumidity);

internal sealed record ClimateEvent(DateOnly Date, string Kind, TimeOnly Start, TimeOnly End, string Summary,
    int? Co2Drop = null, double? TempDelta = null, int? PeakCo2 = null);

// Extracts compact intra day climate transitions from 5 minute buckets 
// So 180 day prompts can surface window open ventilation drops, high CO2 periods, and quick temperature swings
internal static class ClimateEventDetector
{
    private static readonly TimeSpan MaxWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(35);
    private static readonly TimeSpan ContiguousGap = TimeSpan.FromMinutes(15);

    public static Dictionary<DateOnly, List<ClimateEvent>> Detect(IReadOnlyList<ClimateBucket> buckets, AppClock clock)
    {
        var result = new Dictionary<DateOnly, List<ClimateEvent>>();
        if (buckets.Count < 2)
            return result;

        var ventRanges = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        DetectVentilation(buckets, clock, result, ventRanges);
        DetectHighCo2(buckets, clock, result);
        DetectThermalSwings(buckets, clock, result, ventRanges);

        foreach (var list in result.Values)
            list.Sort((a, b) => a.Start.CompareTo(b.Start));

        return result;
    }

    private static void DetectVentilation(IReadOnlyList<ClimateBucket> buckets, AppClock clock,
        Dictionary<DateOnly, List<ClimateEvent>> result, List<(DateTimeOffset Start, DateTimeOffset End)> ventRanges)
    {
        for (var i = 0; i < buckets.Count - 1; i++)
        {
            var start = buckets[i];
            var triggerIdx = -1;

            for (var j = i + 1; j < buckets.Count; j++)
            {
                var elapsed = buckets[j].TimestampUtc - start.TimestampUtc;
                if (elapsed > MaxWindow)
                    break;
                if (buckets[j].TimestampUtc - buckets[j - 1].TimestampUtc > MaxGap)
                    break;

                var drop = start.AvgCo2 - buckets[j].AvgCo2;
                if (drop >= 300 || (start.AvgCo2 >= 1000 && drop / start.AvgCo2 >= 0.25))
                {
                    triggerIdx = j;
                    break;
                }
            }

            if (triggerIdx < 0)
                continue;

            var endIdx = triggerIdx;
            while (endIdx + 1 < buckets.Count)
            {
                var curr = buckets[endIdx];
                var next = buckets[endIdx + 1];
                if (next.TimestampUtc - curr.TimestampUtc > ContiguousGap)
                    break;
                if (curr.AvgCo2 - next.AvgCo2 < 20)
                    break;
                endIdx++;
            }

            var end = buckets[endIdx];
            var co2Drop = (int)Math.Round(start.AvgCo2 - end.AvgCo2);
            var tempDelta = Math.Round(end.AvgTemp - start.AvgTemp, 1);
            var startLocal = clock.ToLocalDateTime(start.TimestampUtc);
            var endLocal = clock.ToLocalDateTime(end.TimestampUtc);

            var summary = string.Create(CultureInfo.InvariantCulture,
                $"{startLocal:HH:mm}-{endLocal:HH:mm} vent: CO2 {start.AvgCo2:F0}->{end.AvgCo2:F0} ppm, temp {start.AvgTemp:F1}->{end.AvgTemp:F1} C");

            AddEvent(result, new ClimateEvent(DateOnly.FromDateTime(startLocal), "vent",
                TimeOnly.FromDateTime(startLocal), TimeOnly.FromDateTime(endLocal),
                summary, co2Drop, tempDelta));

            ventRanges.Add((start.TimestampUtc - ContiguousGap, end.TimestampUtc + ContiguousGap));

            i = endIdx;
            while (i + 1 < buckets.Count && buckets[i + 1].TimestampUtc - end.TimestampUtc < ContiguousGap)
                i++;
        }
    }

    private static void DetectHighCo2(IReadOnlyList<ClimateBucket> buckets, AppClock clock,
        Dictionary<DateOnly, List<ClimateEvent>> result)
    {
        var i = 0;
        while (i < buckets.Count)
        {
            if (buckets[i].AvgCo2 < 1200)
            {
                i++;
                continue;
            }

            var endIdx = i;
            var peakIdx = i;
            while (endIdx + 1 < buckets.Count && buckets[endIdx + 1].AvgCo2 >= 1200 &&
                   buckets[endIdx + 1].TimestampUtc - buckets[endIdx].TimestampUtc <= ContiguousGap)
            {
                endIdx++;
                if (buckets[endIdx].AvgCo2 > buckets[peakIdx].AvgCo2)
                    peakIdx = endIdx;
            }

            if (buckets[endIdx].TimestampUtc - buckets[i].TimestampUtc >= TimeSpan.FromMinutes(10))
            {
                var startLocal = clock.ToLocalDateTime(buckets[i].TimestampUtc);
                var endLocal = clock.ToLocalDateTime(buckets[endIdx].TimestampUtc);
                var peakLocal = clock.ToLocalDateTime(buckets[peakIdx].TimestampUtc);
                var peakCo2 = (int)Math.Round(buckets[peakIdx].AvgCo2);

                var summary = string.Create(CultureInfo.InvariantCulture, $"{startLocal:HH:mm}-{endLocal:HH:mm} high_co2: peak {peakCo2} ppm at {peakLocal:HH:mm}");

                AddEvent(result, new ClimateEvent(DateOnly.FromDateTime(startLocal), "high_co2",
                    TimeOnly.FromDateTime(startLocal), TimeOnly.FromDateTime(endLocal),
                    summary, PeakCo2: peakCo2));
            }

            i = endIdx + 1;
        }
    }

    private static void DetectThermalSwings(IReadOnlyList<ClimateBucket> buckets, AppClock clock,
        Dictionary<DateOnly, List<ClimateEvent>> result, List<(DateTimeOffset Start, DateTimeOffset End)> ventRanges)
    {
        for (var i = 0; i < buckets.Count - 1; i++)
        {
            var start = buckets[i];
            if (OverlapsVent(start.TimestampUtc, ventRanges))
                continue;

            var triggerIdx = -1;
            for (var j = i + 1; j < buckets.Count; j++)
            {
                if (buckets[j].TimestampUtc - start.TimestampUtc > MaxWindow)
                    break;

                if (buckets[j].TimestampUtc - buckets[j - 1].TimestampUtc > MaxGap)
                    break;

                if (OverlapsVent(buckets[j].TimestampUtc, ventRanges))
                    break;

                if (Math.Abs(buckets[j].AvgTemp - start.AvgTemp) >= 1.5)
                {
                    triggerIdx = j;
                    break;
                }
            }

            if (triggerIdx < 0)
                continue;

            var end = buckets[triggerIdx];
            var delta = Math.Round(end.AvgTemp - start.AvgTemp, 1);
            var kind = delta < 0 ? "temp_drop" : "temp_rise";
            var startLocal = clock.ToLocalDateTime(start.TimestampUtc);
            var endLocal = clock.ToLocalDateTime(end.TimestampUtc);

            var summary = string.Create(CultureInfo.InvariantCulture, $"{startLocal:HH:mm}-{endLocal:HH:mm} {kind}: temp {start.AvgTemp:F1}->{end.AvgTemp:F1} C");

            AddEvent(result, new ClimateEvent(DateOnly.FromDateTime(startLocal), kind,
                TimeOnly.FromDateTime(startLocal), TimeOnly.FromDateTime(endLocal),
                summary, TempDelta: delta));

            i = triggerIdx;
        }
    }

    private static bool OverlapsVent(DateTimeOffset ts, List<(DateTimeOffset Start, DateTimeOffset End)> ventRanges)
    {
        foreach (var (s, e) in ventRanges)
        {
            if (ts >= s && ts <= e)
                return true;
        }
        return false;
    }

    private static void AddEvent(Dictionary<DateOnly, List<ClimateEvent>> map, ClimateEvent evt)
    {
        if (!map.TryGetValue(evt.Date, out var list))
            map[evt.Date] = list = [];
        list.Add(evt);
    }
}
