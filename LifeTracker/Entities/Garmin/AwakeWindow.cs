namespace LifeTracker.Entities.Garmin;

// Derived record of the gap between the end of one sleep session and the start of the next
// Not persisted, there's no EF mapping or DbSet
// Primary constructor params PriorSleep and SubsequentSleep become auto generated get only properties
public record AwakeWindow(DailySleep PriorSleep, DailySleep SubsequentSleep)
{
    // The sleep session we use the wake(end) time from
    public DateOnly PriorSleepID => PriorSleep.Date;

    // The following sleep session we use the sleep start time from
    public DateOnly SubsequentSleepID => SubsequentSleep.Date;

    // Start and end times for the AwakeWindow, thus using the end time of prior sleep
    public DateTimeOffset StartLocal => PriorSleep.EndLocal;
    public DateTimeOffset EndLocal => SubsequentSleep.StartLocal;
    public TimeSpan Duration => EndLocal - StartLocal;
}
