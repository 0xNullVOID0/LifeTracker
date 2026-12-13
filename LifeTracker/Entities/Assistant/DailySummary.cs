namespace LifeTracker.Entities.Assistant;

public class DailySummary : BaseEntity
{
    public DateOnly Date { get; set; }
    public string Content { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
}
