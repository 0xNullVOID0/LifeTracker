using System.Threading.Channels;
using LifeTracker.Configuration;
using Microsoft.Extensions.Options;

namespace LifeTracker.Services;

internal sealed class GarminBackfillService(IServiceScopeFactory scopes, IOptions<GarminSyncOptions> options,
    TimeProvider time, ILogger<GarminBackfillService> logger) : BackgroundService
{
    internal const int MaxDays = 3660;
    private readonly object _gate = new();
    private readonly Channel<Job> _queue = Channel.CreateBounded<Job>(1);
    private Job? _latest;

    internal Job? TryStart(DateOnly start, DateOnly end)
    {
        lock (_gate)
        {
            if (_latest is { Finished: false }) return null;

            var job = new Job(Guid.NewGuid(), start, end, "queued");
            if (!_queue.Writer.TryWrite(job)) return null;

            _latest = job;
            return job;
        }
    }

    internal Job? Get(Guid id)
    {
        lock (_gate) return _latest?.Id == id ? _latest : null;
    }

    private Job Update(Job job)
    {
        lock (_gate) return _latest = job;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var batchDays = Math.Min(31, settings.MaxRangeDays);
        var cooldown = TimeSpan.FromSeconds(settings.BackfillCooldownSeconds);

        await foreach (var queued in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            var job = queued;
            var next = job.Start;

            try
            {
                while (true)
                {
                    job = Update(job with { Status = "running", NextDate = next });
                    var end = next.AddDays(Math.Min(batchDays, job.End.DayNumber - next.DayNumber + 1) - 1);
                    GarminBridgeService.BackfillResult result;

                    await using (var scope = scopes.CreateAsyncScope())
                    {
                        var bridge = scope.ServiceProvider.GetRequiredService<GarminBridgeService>();
                        result = await bridge.SyncDateRange(next, end, stoppingToken);
                    }

                    job = job with { Synced = job.Synced + result.Synced, Empty = job.Empty + result.Empty };

                    if (result.StoppedAt is { } stopped)
                    {
                        Update(job with { Status = "failed", NextDate = stopped, Error = "Garmin bridge sync failed. See server logs." });
                        break;
                    }

                    if (end == job.End)
                    {
                        Update(job with { Status = "completed", NextDate = null });
                        break;
                    }

                    next = end.AddDays(1);
                    job = Update(job with { Status = "cooldown", NextDate = next });
                    await Task.Delay(cooldown, time, stoppingToken);
                }
            }

            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            
            catch (Exception ex)
            {
                logger.LogError(ex, "Garmin backfill {JobId} failed in the batch starting at {Date}", job.Id, next);
                Update(job with { Status = "failed", NextDate = next, Error = "Garmin backfill failed. See server logs." });
            }

            // A new job also waits before issuing bridge requests, even after failures.
            await Task.Delay(cooldown, time, stoppingToken);
        }
    }

    internal sealed record Job(Guid Id, DateOnly Start, DateOnly End, string Status, int Synced = 0, int Empty = 0,
        DateOnly? NextDate = null, string? Error = null)
    {
        internal bool Finished => Status is "completed" or "failed";
    }
}
