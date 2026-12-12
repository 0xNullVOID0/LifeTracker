using System.ComponentModel;
using System.Text.Json.Serialization;
using LifeTracker.Entities.ESP32;

namespace LifeTracker.DTOs.ESP32;

public sealed record RoomClimateMeasurementDTO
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

    public RoomClimateMeasurement ToEntity() => new()
    {
        Timestamp = Timestamp,
        CO2 = CO2,
        Temperature = Temperature,
        Humidity = Humidity
    };
}
