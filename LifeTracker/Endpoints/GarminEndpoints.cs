using LifeTracker.Entities.Garmin;
using LifeTracker.Filters;
using LifeTracker.Services;
using static LifeTracker.Endpoints.EndpointHelpers;

namespace LifeTracker.Endpoints;

public static class GarminEndpoints
{
    public static IEndpointRouteBuilder MapGarminEndpoints(this IEndpointRouteBuilder routes)
    {
        // Set route prefix and Error filter for group to turn expected Exceptions into proper ProblemDetails without unneccesary dev exception page bloat
        var group = routes.MapGroup("/garmin").WithTags("Garmin").AddEndpointFilter(GarminBridgeErrorFilter.Handle);

        // TODO cancellation tokens?

        // Optional date parameter for majority of routes that expects YYYY-MM-dd format(defaults to today)

        // TODO add limits, rate limits, .WithLimit
        // Get Endpoints
        group.MapGet("/all", async (DateOnly? start, DateOnly? end, GarminBridgeService service, CancellationToken cancellationToken) =>
            {
                // Only reject when both start & from are given but reversed (to < from)
                // Null check with { } and extract values into from and to for quick shorthand checks 
                if (start is { } from && end is { } to && to < from)
                    return Results.Problem(title: "Invalid Date Range",
                        detail: $"End date ({to:yyyy-MM-dd}) must not be before start date ({from:yyyy-MM-dd}).",
                        statusCode: StatusCodes.Status400BadRequest);

                var data = await service.GetAllGarminDays(start, end, cancellationToken);
                return data.Count > 0 ? Results.Ok(data) : Results.NoContent();
            })
            .WithName("GetAllGarminDays").WithSummary("Get all stored Garmin days data from the database")
            .WithDescription("Returns list of composite GarminDay objects for every day that has heart, stress, sleep and or HRV from the database. Optional inclusive start/end (yyyy-MM-dd) limit the range read from the database.")
            .Produces<IReadOnlyList<GarminDay>>(StatusCodes.Status200OK).Produces(StatusCodes.Status204NoContent);

        group.MapPost("/sync/backfill", async (int? days, GarminBridgeService service, CancellationToken cancellationToken) =>
                {
                    if (await GarminEndpointExtensions.EnsureBridgeAvailable(service) is { } bridgeProblem)
                        return bridgeProblem;

                    try
                    {
                        return Results.Ok(await service.SyncRecentDays(days ?? 14, cancellationToken));
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return Results.StatusCode(499);
                    }
                })
            .WithName("SyncRecentDays").WithSummary("Sync recent Garmin days into the the database")
            .WithDescription("Starts backfilling, syncing all Garmin data from the oldest given date to today.")
            .Produces<GarminBridgeService.BackfillResult>(200).ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/sync/range", async (DateOnly? start, DateOnly? end, GarminBridgeService service, CancellationToken cancellationToken) =>
                {
                    if (await GarminEndpointExtensions.EnsureBridgeAvailable(service) is { } bridgeProblem)
                        return bridgeProblem;

                    try
                    {
                        return Results.Ok(await service.SyncDateRange(start, end, cancellationToken));
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Client cancelled or disconnected, no response is read
                        return Results.StatusCode(499);
                    }
                    catch (ArgumentException ex) // invalid range (end before start, future dates, over 31 days)
                    {
                        return Results.Problem(title: "Invalid Date Range", detail: ex.Message,
                            statusCode: StatusCodes.Status400BadRequest);
                    }
                })
            .WithName("SyncDateRange").WithSummary("Sync a specific date range of Garmin days into the database")
            .WithDescription("Syncs all Garmin data from the start date up to and including the end date (defaults to the start date). Ranges are limited to the configured maximum (RateLimiting:GarminSync:MaxRangeDays, default 31 days).")
            .Produces<GarminBridgeService.BackfillResult>(200).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        
        // Add DateQueryFilter to all routes below, handles date validation and sets date to today by default if no param given
        RouteGroupBuilder dated = group.MapGroup(string.Empty).AddEndpointFilter(DateQueryFilter.ResolveDate);

        dated.MapGarminGet("/day", (service, date) => service.GetAllDataByDay(date))
            .ConfigureRoute<GarminDay>("GetAllDataByDay", "Get all Garmin data for a specific day",
                "Returns all user's available Garmin data for a specific day from the database");

        dated.MapGarminGet("/heartrate", (service, date) => service.GetHeartRateByDay(date))
            .ConfigureRoute<DailyHeartRate>("GetHeartRateByDay", "Get stored heart rate for a specific day",
                "Returns DailyHeartRate and its HeartRateSamples from the database");

        dated.MapGarminGet("/stress", (service, date) => service.GetStressByDay(date))
            .ConfigureRoute<DailyStress>("GetStressByDay", "Get stored stress for a specific day",
                "Returns DailyStress from the database");

        dated.MapGarminGet("/sleep", (service, date) => service.GetSleepByDay(date))
            .ConfigureRoute<DailySleep>("GetSleepByDay", "Get stored sleep for a specific day",
                "Returns DailySleep from the database");

        dated.MapGarminGet("/hrv", (service, date) => service.GetHrvByDay(date))
            .ConfigureRoute<DailyHRV>("GetHrvByDay", "Get stored HRV for a specific day",
                "Returns DailyHRV and its HrvSamples from the database. HRV is only available for days that also have sleep data");
        
        dated.MapGarminGet("/sleep/awake-window", (service, date) => service.CalcAwakeWindow(date))
            .ConfigureRoute<AwakeWindow>("CalcAwakeWindow", "Calculates the awake window for the given day",
                "Calculates and returns the AwakeWindow by measuring the gap between the end of the preceding sleep session and the start of the subsequent sleep session for the given day.");
        
        dated.MapGarminPost("/sync/heartrate", (service, date) => service.SyncHeartRateByDay(date))
            .ConfigureRoute<DailyHeartRate>("SyncHeartRateByDay", "Sync Garmin heart rate data",
                "Fetches and syncs user's heart rate data for a specific day to the database");

        dated.MapGarminPost("/sync/stress", (service, date) => service.SyncStressLevelByDay(date))
            .ConfigureRoute<DailyStress>("SyncStressLevelByDay", "Sync Garmin stress data",
                "Fetches and syncs user's stress level data for a specific day to the database");

        dated.MapGarminPost("/sync/sleep", (service, date) => service.SyncSleepByDay(date))
            .ConfigureRoute<DailySleep>("SyncSleepByDay", "Sync Garmin sleep data",
                "Fetches and syncs user's sleep data for a specific day to the database");

        dated.MapGarminPost("/sync/day", (service, date) => service.SyncAllDataByDay(date))
            .ConfigureRoute<GarminDay>("SyncAllDataByDay", "Sync all Garmin data for a specific day",
                "Fetches and syncs all user's available Garmin data for a specific day to the database");

        return routes;
    }
}

public static class GarminEndpointExtensions
{
    public static async Task<IResult?> EnsureBridgeAvailable(GarminBridgeService service) =>
        await service.IsBridgeAvailable() ? null : Results.Problem(title: "Service Unavailable", 
            detail: "The Garmin Connect Bridge is not running or unreachable.", 
            statusCode: StatusCodes.Status503ServiceUnavailable);
    
    public static RouteHandlerBuilder MapGarminGet<T>(this IEndpointRouteBuilder routes, string route, Func<GarminBridgeService, DateOnly, Task<T?>> action) where T : class => 
        routes.MapGet(route, async (DateOnly? date, GarminBridgeService service) => OkOrNoContent(await action(service, DateQueryFilter.Resolved(date))));

    public static RouteHandlerBuilder MapGarminPost<T>(this IEndpointRouteBuilder routes, string route, Func<GarminBridgeService, DateOnly, Task<T?>> action) where T : class => 
        routes.MapPost(route, async (DateOnly? date, GarminBridgeService service) => await EnsureBridgeAvailable(service) ?? OkOrNoContent(await action(service, DateQueryFilter.Resolved(date))));
}
