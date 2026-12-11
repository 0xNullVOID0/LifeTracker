using System.ComponentModel;

namespace LifeTracker.Entities.Garmin;

// HRV only reaches us through the sleep payload, so a day has HRV data only when it also has sleep data
public class DailyHRV : GarminEntity
{
    [DefaultValue(73.0)]
    public double? AvgOvernightHrv { get; set; }

    [DefaultValue("BALANCED")]
    public string? Status { get; set; }

    public List<HrvSample> Samples { get; set; } = [];
}
