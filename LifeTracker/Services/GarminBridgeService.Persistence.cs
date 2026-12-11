using LifeTracker.Entities.Garmin;
using Microsoft.EntityFrameworkCore;

namespace LifeTracker.Services;

// Partial class to separate persistence logic and make it less cluttered
public partial class GarminBridgeService
{
    // Upserts DailyHeartRate with it's related HeartRateSamples
    internal async Task SaveDailyHeartRate(DailyHeartRate dailyHeart, CancellationToken cancellationToken = default)
    {
        if (dailyHeart is null)
            return;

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

                // Delete old samples from the context to prevent orphaned records/foreign key conflicts
                context.HeartRateSamples.RemoveRange(existing.Samples);

                // Attach the new sample list
                existing.Samples = dailyHeart.Samples;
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

    // TODO proper handling of same timestamp data, either all local or all gmt,

    // Upserts the DailySleep summary for a date
    internal async Task SaveDailySleep(DailySleep dailySleep, CancellationToken cancellationToken = default)
    {
        if (dailySleep is null)
            return;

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

                // Delete old samples from the context to prevent orphaned records/foreign key conflicts
                context.HrvSamples.RemoveRange(existing.Samples);

                // Attach the new sample list
                existing.Samples = dailyHrv.Samples;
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
            logger.LogError(ex, "Database error occurred while trying to save/update DailyStress for date {Date}.",
                dailyStress.Date);
            throw;
        }
    }
}
