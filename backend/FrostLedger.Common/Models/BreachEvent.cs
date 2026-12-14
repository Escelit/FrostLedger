namespace FrostLedger.Common.Models;

public enum BreachType
{
    TemperatureExcursion,
    HumidityExcursion,
    ShockEvent,
    CustodyGap,
    SensorTamper,
    MktExceeded
}

/// <summary>
/// Represents a confirmed cold chain violation identified by the
/// AnomalyDetector, before it is written to the on-chain BreachOracle.
/// </summary>
public sealed record BreachEvent
{
    public required Guid BreachId { get; init; }
    public required string ShipmentId { get; init; }
    public required string LegId { get; init; }
    public required BreachType BreachType { get; init; }

    /// <summary>When the excursion began.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the excursion ended (or current time if ongoing).</summary>
    public required DateTimeOffset EndedAt { get; init; }

    public TimeSpan Duration => EndedAt - StartedAt;

    /// <summary>
    /// Maximum deviation from the allowed range.
    /// For temperature: degrees Celsius above max or below min.
    /// For humidity: percent above max.
    /// For shock: g-force above threshold.
    /// </summary>
    public required double MaxDeviation { get; init; }

    /// <summary>SHA-256 hex of the evidence package (batch IDs + ML report JSON).</summary>
    public required string EvidenceHash { get; init; }

    /// <summary>Confidence score from the ML model (0.0–1.0).</summary>
    public required double ConfidenceScore { get; init; }

    /// <summary>Readings that contributed to this breach (for evidence package).</summary>
    public IReadOnlyList<SensorReading> EvidenceReadings { get; init; } = [];
}
