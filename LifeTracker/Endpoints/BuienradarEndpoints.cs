using LifeTracker.Entities.Buienradar;
using LifeTracker.Services;
using static LifeTracker.Endpoints.EndpointHelpers;


namespace LifeTracker.Endpoints;

public static class BuienradarEndpoints
{
    public static IEndpointRouteBuilder MapBuienradarEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/buienradar", async (DateTimeOffset? start, DateTimeOffset? end, BuienradarService service) =>
            {
                var data = await service.GetAll(start, end);
                return OkOrNoContent(data);
            }).WithName("GetAllBuienradar").WithTags("Buienradar")
            .WithSummary("Get Buienradar station measurements from DB")
            .WithDescription("Returns stored Buienradar station measurements, optionally filtered by inclusive start/end timestamps.")
            .Produces<List<BuienradarStationMeasurement>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        routes.MapPost("/buienradar", async (BuienradarService service) =>
            {
                var data = await service.SyncStationMeasurement();
                return OkOrNoContent(data);
            }).WithName("SyncBuienradar").WithTags("Buienradar")
            .WithSummary("Sync latest Buienradar station measurement").WithDescription(
                "Fetches the configured weather station(currently Heino) from their feed and stores it to DB (if the feed has been updated(timestamp is new))")
            .Produces<BuienradarStationMeasurement>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent);

        return routes;
    }
}
