using LifeTracker.Entities.ESP32;
using LifeTracker.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LifeTracker.Services;

// Raw shape of the SQL GROUP BY result; EF maps columns by name.
internal sealed class MinuteBucket
{
    public DateTimeOffset Minute { get; set; }
    public double CO2 { get; set; }
    public double Temperature { get; set; }
    public double Humidity { get; set; }
}

public class ESP32Service
{
    private readonly HttpClient _httpClient;
    private readonly AppDbContext _context;
    private readonly AppClock _clock;
    private readonly ILogger<ESP32Service> _logger;

    // Group and average the (15s) measurements into minutes on the DB side instead of fetching all the rows first and doing it in C#
    // Less data over the wire and way less API memory, Postgres still scans the same rows
    private const string minuteBucketSql = """
        SELECT date_trunc('minute', m."Timestamp" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC' AS "Minute",
               avg(m."CO2") AS "CO2",
               avg(m."Temperature") AS "Temperature",
               avg(m."Humidity") AS "Humidity"
        FROM "RoomClimateMeasurements" AS m WHERE m."Timestamp" >= @start 
        AND (m."Timestamp" < @end OR (@includeEnd AND m."Timestamp" = @end))
        GROUP BY 1 ORDER BY 1
        """;

    public ESP32Service(HttpClient httpClient, AppDbContext context, ILogger<ESP32Service> logger, AppClock clock)
    {
        _httpClient = httpClient;
        _context = context;
        _logger = logger;
        _clock = clock;
    }

    public async Task<List<RoomClimateMeasurement>?> GetByDay(DateOnly date)
    {
        // The date is a calendar day in Time:ZoneID (Amsterdam), not UTC and charts render local time, so local midnight is the day boundary and DST is handled by AppClock
        var start = _clock.StartOfLocalDay(date);
        var end = _clock.StartOfLocalDay(date.AddDays(1));

        // Half-open (local 00:00, next local 00:00): a row at midnight on the 7th counts for the 7th only, so adjacent days can't double-chart it
        // GetRange keeps its end inclusive on purpose.
        return await GetMinuteBuckets(start, end, endInclusive: false);
    }

    public async Task<List<RoomClimateMeasurement>?> GetRange(DateTimeOffset start, DateTimeOffset end)
    {
        return await GetMinuteBuckets(start, end, endInclusive: true);
    }

    // Average the 15s ingest to 1 minute samples to not overload the charts on frontend and improve performance
    private async Task<List<RoomClimateMeasurement>?> GetMinuteBuckets(DateTimeOffset start, DateTimeOffset end, bool endInclusive)
    {
        var buckets = await _context.Database.SqlQueryRaw<MinuteBucket>(minuteBucketSql, new NpgsqlParameter("start", start), 
            new NpgsqlParameter("end", end), new NpgsqlParameter("includeEnd", endInclusive)).ToListAsync();

        if (buckets.Count == 0)
            return null;

        return buckets.Select(b => new RoomClimateMeasurement
        {
            // Stored timestamps are UTC, truncated minutes are therefore UTC minute boundaries.
            Timestamp = b.Minute,
            CO2 = (int)Math.Round(b.CO2, MidpointRounding.ToEven),
            Temperature = (float)b.Temperature,
            Humidity = (float)b.Humidity
        }).ToList();
    }

    public async Task<RoomClimateMeasurement?> SaveRoomClimate(RoomClimateMeasurement? roomClimate)
    {
        if (roomClimate is null)
            return null;

        try
        {
            _context.RoomClimateMeasurements.Add(roomClimate);
            await _context.SaveChangesAsync();
            return roomClimate;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Retried ESP32 POSTs hit IX_RoomClimateMeasurements_Timestamp_Unique; treat as idempotent.
            _context.Entry(roomClimate).State = EntityState.Detached;
            _logger.LogInformation("Duplicate RoomClimateMeasurement for {Timestamp} ignored (idempotent retry)", roomClimate.Timestamp);
            return roomClimate;
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Database error occurred while trying to save RoomClimateMeasurement");
            throw;
        }
    }
}
