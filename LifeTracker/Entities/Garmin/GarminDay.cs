namespace LifeTracker.Entities.Garmin;

// Composite read model combining a day's heart rate, stress and sleep. Not persisted and not mapped by EF
// The 3 parts are separate tables keyed by Date and any part may be null because Garmin returns them from separate syncs
public class GarminDay : GarminEntity
{
    public DailyHeartRate? HeartRate { get; set; }
    public DailyStress? Stress { get; set; }
    public DailySleep? Sleep { get; set; }

    public GarminDay(DateOnly date, DailyHeartRate? heartRate, DailyStress? stress, DailySleep? sleep)
    {
        Date = date;
        HeartRate = heartRate;
        Stress = stress;
        Sleep = sleep;
    }
}
