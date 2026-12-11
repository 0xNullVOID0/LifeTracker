namespace LifeTracker.Entities.Garmin;

// Composite read model combining a day's heart rate, stress, sleep and HRV. Not persisted and not mapped by EF
// The 4 parts are separate tables keyed by Date and any part may be null because Garmin returns them from separate syncs
public class GarminDay : GarminEntity
{
    public DailyHeartRate? HeartRate { get; set; }
    public DailyStress? Stress { get; set; }
    public DailySleep? Sleep { get; set; }
    public DailyHRV? Hrv { get; set; }

    public GarminDay(DateOnly date, DailyHeartRate? heartRate, DailyStress? stress, DailySleep? sleep, DailyHRV? hrv = null)
    {
        Date = date;
        HeartRate = heartRate;
        Stress = stress;
        Sleep = sleep;
        Hrv = hrv;
    }
}
