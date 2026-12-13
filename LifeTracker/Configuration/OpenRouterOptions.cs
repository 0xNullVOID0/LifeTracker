namespace LifeTracker.Configuration;

public sealed class OpenRouterOptions
{
    public const string Section = "OpenRouter";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "deepseek/deepseek-v4.1-flash-1017";
}
