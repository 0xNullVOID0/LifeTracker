using System.ComponentModel;
using System.Text.Json.Serialization;

namespace LifeTracker.Entities.Garmin;

public class HrvSample : GarminEntity
{
    [JsonIgnore] // prevents serialization from jumping back up to the parent entity
    public DailyHRV DailyHRV { get; set; } = null!; // navigation property

    public DateTimeOffset Timestamp { get; set; } // composite PK together with Date, 5 min cadence unlike heart rate

    [DefaultValue(60.0)]
    public double Value { get; set; } // HRV in milliseconds
}
