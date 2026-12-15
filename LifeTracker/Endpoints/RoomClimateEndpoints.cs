using LifeTracker.DTOs.ESP32;
using LifeTracker.Entities.ESP32;
using LifeTracker.Filters;
using LifeTracker.Infrastructure;
using LifeTracker.Services;
using Microsoft.EntityFrameworkCore;
using static LifeTracker.Endpoints.EndpointHelpers;


namespace LifeTracker.Endpoints;

public static class RoomClimateEndpoints
{
    public static IEndpointRouteBuilder MapRoomClimateEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/room-climate").WithTags("RoomClimate");

        routes.MapGet("/climate/available-days", async (DateOnly month, AppDbContext db, AppClock clock, CancellationToken cancellationToken) =>
        {
            if (month.Day != 1)
                return Results.Problem(title: "Use the first date of the month", statusCode: StatusCodes.Status400BadRequest);

            var today = clock.Today();
            var count = Math.Clamp(today.DayNumber - month.DayNumber + 1, 0, DateTime.DaysInMonth(month.Year, month.Month));
            var dates = Enumerable.Range(0, count).Select(month.AddDays).ToArray();
            var starts = dates.Select(clock.StartOfLocalDay).ToArray();
            var ends = dates.Select(day => clock.StartOfLocalDay(day.AddDays(1))).ToArray();
            var days = await db.Database.SqlQuery<ClimateAvailabilityDay>($"""
                SELECT day AS "Date",
                       EXISTS (SELECT 1 FROM "RoomClimateMeasurements" WHERE "Timestamp" >= start_utc AND "Timestamp" < end_utc) AS "Indoor",
                       EXISTS (SELECT 1 FROM "BuienradarStationMeasurements" WHERE "Timestamp" >= start_utc AND "Timestamp" < end_utc) AS "Outdoor"
                FROM unnest({dates}, {starts}, {ends}) AS bounds(day, start_utc, end_utc)
                ORDER BY day
                """).ToListAsync(cancellationToken);
            return Results.Ok(days.Where(day => day.Indoor || day.Outdoor));
        }).WithTags("RoomClimate", "Buienradar").WithSummary("Get days with indoor or outdoor measurements in a month");

        group.MapGet("/", async (DateTimeOffset? start, DateTimeOffset? end, ESP32Service service, AppClock clock) =>
            {
                if (!start.HasValue && !end.HasValue)
                    return OkOrNoContent(await service.GetByDay(clock.Today()));

                var (from, to) = DateQueryFilter.ResolveDayBoundedRange(start, end, clock);
                return OkOrNoContent(await service.GetRange(from, to));
            }).WithName("GetRoomClimate")
            .WithSummary("Get room climate measurements")
            .WithDescription("Get measurements by optional start/end range or defaults to today without any parameters.")
            .Produces<List<RoomClimateMeasurement>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapGet("/day", async (DateOnly? date, ESP32Service service) =>
                OkOrNoContent(await service.GetByDay(DateQueryFilter.Resolved(date))))
            .AddEndpointFilter(DateQueryFilter.ResolveDate)
            .WithName("GetRoomClimateByDay")
            .WithSummary("Get room climate measurements for a specific day")
            .WithDescription("Returns measurements for the given day")
            .Produces<List<RoomClimateMeasurement>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        // TODO fix handling route getting bad, wrong or not filled in json values
        group.MapPost("/", async (RoomClimateMeasurementDTO body, ESP32Service service) =>
        {
            await service.SaveRoomClimate(body.ToEntity());
            return Results.Ok(new { success = true });                                                                                            
        }).WithName("PostRoomClimate").WithSummary("Ingest room climate measurements from ESP32 sensors")
        .AllowAnonymous()
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .AddEndpointFilter(DeviceKeyFilter.Require); // ESP32 uses device key instead of JWT for auth


        return routes;
    }

    private sealed record ClimateAvailabilityDay(DateOnly Date, bool Indoor, bool Outdoor);
}
