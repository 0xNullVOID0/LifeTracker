using System.Text.Json.Serialization;

namespace LifeTracker.Entities.Garmin;

// Garmin's documented overnight HRV statuses
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HrvStatus
{
    Balanced,   // within personal baseline
    Unbalanced, // above or below baseline
    Low,        // well below baseline
    Poor,       // baseline below age based norms
    Unknown // a fallback for any value Garmin sends that hasn't been mapped yet so a valid status never gets rejected because its new
}
