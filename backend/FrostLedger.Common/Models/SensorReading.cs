namespace FrostLedger.Common.Models;

/// <summary>
/// A single data point from an IoT sensor attached to a shipment.
/// </summary>
public sealed record SensorReading
{
    /// <summary>Globally unique reading identifier (UUID v4).</summary>
    public required Guid ReadingId { get; init; }

    /// <summary>The shipment this reading belongs to.</summary>
    public required string ShipmentId { get; init; }

    /// <summary>The custody leg this reading was collected during.</summary>
    public required string LegId { get; init; }

    /// <summary>Unique identifier of the physical sensor device.</summary>
    public required string DeviceId { get; init; }

    /// <summary>UTC timestamp of the reading.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Temperature in degrees Celsius (floating point for raw data).</summary>
    public required double TemperatureCelsius { get; init; }

    /// <summary>Relative humidity percentage (0–100).</summary>
    public required double HumidityPercent { get; init; }

    /// <summary>
    /// Optional shock/vibration reading in g-force.
    /// Null if the sensor does not support accelerometry.
    /// </summary>
    public double? ShockGForce { get; init; }

    /// <summary>Ed25519 signature of the reading payload by the device key.</summary>
    public required string DeviceSignatureBase64 { get; init; }

    // ── Derived helpers ──────────────────────────────────────────────────────

    /// <summary>Temperature in tenths of a degree (integer, as stored on-chain).</summary>
    public int TemperatureDeciDegrees => (int)Math.Round(TemperatureCelsius * 10);

    /// <summary>Humidity in tenths of a percent (integer, as stored on-chain).</summary>
    public int HumidityDeciPercent => (int)Math.Round(HumidityPercent * 10);
}
