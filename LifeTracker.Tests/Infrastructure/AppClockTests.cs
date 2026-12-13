using System.Globalization;
using LifeTracker.Configuration;
using LifeTracker.Infrastructure;
using Microsoft.Extensions.Options;

namespace LifeTracker.Tests.Infrastructure;

// Europe/Amsterdam is UTC+1 (CET) in winter and UTC+2 (CEST) in summer
// Every date scoped endpoint resolves "today" and day boundaries through AppClock
// So these pin the "few minutes either side of local midnight" behavior that a naive UTC implementation gets wrong
public class AppClockTests
{
    static AppClock ClockAt(string utcNow) =>
        new(new TestTimeProvider { Now = Parse(utcNow) }, Options.Create(new TimeOptions()));

    static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-01-01T22:58:00Z", "2026-01-01")] // 23:58 CET
    [InlineData("2026-01-01T23:02:00Z", "2026-01-02")] // 00:02 CET
    [InlineData("2026-07-01T21:58:00Z", "2026-07-01")] // 23:58 CEST
    [InlineData("2026-07-01T22:02:00Z", "2026-07-02")] // 00:02 CEST
    public void Today_UsesLocalMidnightNotUtc(string utcNow, string expected)
    {
        Assert.Equal(DateOnly.Parse(expected), ClockAt(utcNow).Today());
    }

    [Theory]
    [InlineData("2026-01-01T22:58:00Z", "2026-01-01")] // 23:58 CET
    [InlineData("2026-01-01T23:02:00Z", "2026-01-02")] // 00:02 CET
    [InlineData("2026-07-01T21:58:00Z", "2026-07-01")] // 23:58 CEST
    [InlineData("2026-07-01T22:02:00Z", "2026-07-02")] // 00:02 CEST
    public void ToLocalDate_UsesLocalMidnight(string utc, string expected)
    {
        Assert.Equal(DateOnly.Parse(expected), ClockAt("2026-06-01T12:00:00Z").ToLocalDate(Parse(utc)));
    }

    [Theory]
    [InlineData("2026-01-02", "2026-01-01T23:00:00Z")] // CET
    [InlineData("2026-07-02", "2026-07-01T22:00:00Z")] // CEST
    [InlineData("2026-03-29", "2026-03-28T23:00:00Z")] // spring-forward day: local midnight is still CET
    [InlineData("2026-03-30", "2026-03-29T22:00:00Z")] // after spring-forward: CEST
    [InlineData("2026-10-25", "2026-10-24T22:00:00Z")] // fall-back day: local midnight is still CEST
    [InlineData("2026-10-26", "2026-10-25T23:00:00Z")] // after fall-back: CET
    public void StartOfLocalDay_ReturnsUtcInstantOfLocalMidnight(string day, string expectedUtc)
    {
        var clock = ClockAt("2026-06-01T12:00:00Z");

        Assert.Equal(Parse(expectedUtc), clock.StartOfLocalDay(DateOnly.Parse(day)));
        Assert.Equal(TimeSpan.Zero, clock.StartOfLocalDay(DateOnly.Parse(day)).Offset);
    }
}
