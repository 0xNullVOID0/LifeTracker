using System.ComponentModel;
using System.Text.Json.Serialization;

namespace LifeTracker.DTOs.ESP32;

public sealed record RoomClimateIngestDTO
{
    public DateTimeOffset Timestamp { get; init; }

    [DefaultValue(446)]
    public int CO2 { get; init; }

    [JsonPropertyName("temperature")]
    [DefaultValue(19.1f)]
    public float Temperature { get; init; }

    [JsonPropertyName("humidity")]
    [DefaultValue(71.0f)]
    public float Humidity { get; init; }
}
