using LifeTracker.Services;
using Microsoft.Extensions.DependencyInjection;
using static LifeTracker.Endpoints.EndpointHelpers;

namespace LifeTracker.Endpoints;

public static class ActivityWatchEndpoints
{
    public static IEndpointRouteBuilder MapActivityWatchEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/activity-watch").WithTags("ActivityWatch").AddEndpointFilter(DisableInDemo);

        // Fetch events from own DB with optional start and/or end range by timestamp
        group.MapGet("/", async (DateTimeOffset? start, DateTimeOffset? end, ActivityWatchService service) =>
            OkOrNoContent(await service.GetEvents(start, end)))
            .WithName("GetActivityWatchEvents");

        group.MapPost("/sync/all", async (ActivityWatchService service) =>
            await service.SyncBucketEvents() is { } data ? Results.Ok(data) : Results.NotFound()).WithName("SyncAllActivityWatchEvents");

        group.MapPost("/sync/new", async (ActivityWatchService service) =>
            await service.SyncNewBucketEvents() is { } data ? Results.Ok(data) : Results.NotFound()).WithName("SyncNewActivityWatchEvents");

        return routes;
    }

    static async ValueTask<object?> DisableInDemo(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var env = ctx.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>();
        if (env.IsEnvironment("Demo"))
            return Results.Json(new { error = "ActivityWatch is disabled in Demo" }, statusCode: StatusCodes.Status503ServiceUnavailable);

        return await next(ctx);
    }
}
