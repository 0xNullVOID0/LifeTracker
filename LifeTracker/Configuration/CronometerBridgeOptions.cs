namespace LifeTracker.Configuration;

public sealed class CronometerBridgeOptions
{
    public const string Section = "CronometerBridge";
    public string ApiKey { get; set; } = "";
}
