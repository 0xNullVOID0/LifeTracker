using LifeTracker.Configuration;
using LifeTracker.DTOs.Buienradar;
using LifeTracker.Entities.Buienradar;
using LifeTracker.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LifeTracker.Services;

public class BuienradarService
{
    private readonly AppDbContext _context;
    private readonly HttpClient _httpClient;
    private readonly AppClock _clock;
    private readonly int _stationId;

    public BuienradarService(HttpClient httpclient, AppDbContext context, AppClock clock, IOptions<BuienradarOptions> options)
    {
        _httpClient = httpclient;
        _context = context;
        _clock = clock;
        _stationId = options.Value.StationId;
    }

    public async Task<List<BuienradarStationMeasurement>> GetAll(DateTimeOffset? start = null, DateTimeOffset? end = null)
    {
        var query = _context.BuienradarStationMeasurements.AsNoTracking();

        if (start.HasValue)
            query = query.Where(m => m.Timestamp >= start.Value);
            
        if (end.HasValue)
            query = query.Where(m => m.Timestamp <= end.Value);

        return await query.OrderBy(m => m.Timestamp).ToListAsync();
    }

    public async Task<BuienradarStationMeasurement?> SyncStationMeasurement()
    {
        // Get JSON weather data from buienradar
        var data = await _httpClient.GetFromJsonAsync<BuienradarResponse>(_httpClient.BaseAddress);

        var station = data?.Actual?.StationMeasurements?.FirstOrDefault(s => s.StationID == _stationId);

        if (station != null)
            await SaveMeasurement(station);
        return station;
    }

    public async Task SaveMeasurement(BuienradarStationMeasurement measurement)
    {
        // Convert local feed timestamp to UTC for saving to DB and checking for existing record
        measurement.Timestamp = _clock.LocalToUtc(measurement.Timestamp.DateTime);

        // Check if record with composite PK already exists or not before trying to save
        var existing =
            await _context.BuienradarStationMeasurements.FindAsync(measurement.StationID, measurement.Timestamp);

        if (existing is null)
        {
            _context.BuienradarStationMeasurements.Add(measurement);
            await _context.SaveChangesAsync();
        }
    }
}
