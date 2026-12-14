using LifeTracker.Entities.Garmin;
using Microsoft.EntityFrameworkCore;

namespace LifeTracker.Services;

// Partial class to separate persistence logic and make it less cluttered
public partial class GarminBridgeService
{
    // Upserts DailyHeartRate with it's related HeartRateSamples
    internal async Task SaveDailyHeartRate(DailyHeartRate dailyHeart, CancellationToken cancellationToken = default)
    {
        try
        {
            // Check if a record already exists for this date including possible child HeartRateSamples
            var existing = await context.DailyHeartRates.Include(d => d.Samples).FirstOrDefaultAsync(d => d.Date == dailyHeart.Date, cancellationToken);

            if (existing is not null)
            {
                // Update summary properties
                existing.RestingRate = dailyHeart.RestingRate;
                existing.Min = dailyHeart.Min;
                existing.Max = dailyHeart.Max;

                // Sync samples by timestamp, delete removed, update changed and add new ones
                // EF issues individual DELETEs and INSERTs for every sample on resync (and INSERTs on initial sync) so syncing by timestamp only touches changed ones
                SyncSamples(existing.Samples, dailyHeart.Samples, s => s.Timestamp,
                    (dst, src) => { dst.BPM = src.BPM; dst.Sleeping = src.Sleeping; });
            }
            else
            {
                // Insert new entity along with its samples
                context.DailyHeartRates.Add(dailyHeart);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database error occurred while trying to save/update DailyHeartRate for date {Date}", dailyHeart.Date);
            throw;
        }
    }

    // Upserts the DailySleep summary for a date
    internal async Task SaveDailySleep(DailySleep dailySleep, CancellationToken cancellationToken = default)
    {
        DateOnly date = dailySleep.Date;

        try
        {
            var existing = await context.DailySleeps.FirstOrDefaultAsync(x => x.Date == date, cancellationToken);

            // TODO handle multiple sleep per day, checkout naps too
            // update existing values
            if (existing is not null)
            {
                existing.StartGMT = dailySleep.StartGMT;
                existing.EndGMT = dailySleep.EndGMT;
                existing.StartLocal = dailySleep.StartLocal;
                existing.EndLocal = dailySleep.EndLocal;
                existing.SleepTimeSeconds = dailySleep.SleepTimeSeconds;
                existing.DeepSleepSeconds = dailySleep.DeepSleepSeconds;
                existing.LightSleepSeconds = dailySleep.LightSleepSeconds;
                existing.RemSleepSeconds = dailySleep.RemSleepSeconds;
                existing.AwakeSleepSeconds = dailySleep.AwakeSleepSeconds;
                existing.AvgSleepStress = dailySleep.AvgSleepStress;
                existing.AvgHeartRate = dailySleep.AvgHeartRate;
                //existing.RestingHeartRate = dailySleep.RestingHeartRate;
            }
            else
            {
                context.DailySleeps.Add(dailySleep);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database error saving DailySleep for {Date}", dailySleep.Date);
            throw;
        }
    }

    // Upserts DailyHRV with its related HrvSamples, HRV only comes in through the sleep payload
    internal async Task SaveDailyHrv(DailyHRV dailyHrv, CancellationToken cancellationToken = default)
    {
        if (dailyHrv is null)
            return;

        try
        {
            var existing = await context.DailyHRVs.Include(d => d.Samples)
                .FirstOrDefaultAsync(d => d.Date == dailyHrv.Date, cancellationToken);

            if (existing is not null)
            {
                existing.AvgOvernightHrv = dailyHrv.AvgOvernightHrv;
                existing.Status = dailyHrv.Status;

                // Sync samples by timestamp, delete removed, update changed and add new ones
                // EF issues individual DELETEs and INSERTs for every sample on resync (and INSERTs on initial sync) so syncing by timestamp only touches changed ones
                SyncSamples(existing.Samples, dailyHrv.Samples, s => s.Timestamp,
                    (dst, src) => { dst.Value = src.Value; });
            }
            else
            {
                context.DailyHRVs.Add(dailyHrv);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database error occurred while trying to save/update DailyHRV for date {Date}", dailyHrv.Date);
            throw;
        }
    }

    internal async Task SaveDailyStress(DailyStress dailyStress, CancellationToken cancellationToken = default)
    {
        if (dailyStress is null)
            return;

        try
        {
            var existing = await context.DailyStresses.FirstOrDefaultAsync(d => d.Date == dailyStress.Date, cancellationToken);

            // Update record if already exists
            if (existing is not null)
            {
                existing.Average = dailyStress.Average;
                existing.Max = dailyStress.Max;
                // TODO add updatedAt
            }
            else
            {
                context.DailyStresses.Add(dailyStress);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database error occurred while trying to save/update DailyStress for {Date}.", dailyStress.Date);
            throw;
        }
    }

    // Syncs child samples by key instead of EF issuing individual DELETEs and INSERTs for every sample on resync (INSERTs on initial sync) 
    // Both heart rate and HRV sample timestamps are UTC Unix milliseconds, so they share the same key format and SyncSamples can dedupe by timestamp
    // Deletes removed samples, updates changed ones, adds new ones (unchanged samples are skipped entirely)
    // Generic TKey avoids wrapping value type keys like DateTimeOffset timestamps into object on every sample and bloating heap
    private static void SyncSamples<T, TKey>(List<T> existing, List<T> incoming, Func<T, TKey> keySelector, Action<T, T> updateExisting) where TKey : notnull
    {
        if (existing is null || incoming is null)
            return;

        var incomingByKey = incoming.GroupBy(keySelector)
            .ToDictionary(g => g.Key, g => g.First());

        // Remove samples no longer present
        for (int i = existing.Count - 1; i >= 0; i--)
            if (!incomingByKey.ContainsKey(keySelector(existing[i])))
                existing.RemoveAt(i);

        // Update or add
        foreach (var src in incoming)
        {
            var key = keySelector(src);
            var dst = existing.FirstOrDefault(e => EqualityComparer<TKey>.Default.Equals(keySelector(e), key));
            
            if (dst is not null)
                updateExisting(dst, src);
            else
                existing.Add(src);
        }
    }
}
