namespace LifeTracker.Tests;

// Program.cs registers TimeProvider.System and tests can swap it for their own fake
// Setting Now pins the wall clock, leaving it null falls back to the real clock so the rest of the integration tests keep behaving normally
public sealed class TestTimeProvider : TimeProvider
{
    public DateTimeOffset? Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now ?? base.GetUtcNow();
}
