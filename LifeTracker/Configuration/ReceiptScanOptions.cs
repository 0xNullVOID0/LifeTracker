namespace LifeTracker.Configuration;

public sealed class ReceiptScanOptions
{
    public const string Section = "RateLimiting:ReceiptScan";
    public int HourlyLimit { get; set; } = 3;
    public int DailyLimit { get; set; } = 15;
}
