namespace LifeTracker.Configuration;

public sealed class AssistantLoggingOptions
{
    public const string Section = "AssistantLogging";

    // Default on for Assistant diagnostics (question, answer, prompt context) in the local/container logs
    // Set to false for metadata only redaction of Assistant requests
    public bool LogContent { get; set; } = true;
}
