namespace FrostLedger.Common.Models;

/// <summary>
/// Temperature and humidity bounds for a shipment, mirroring what is
/// stored on-chain in ShipmentRegistry.
/// </summary>
public sealed record ShipmentConfig
{
    public required string ShipmentId { get; init; }
    public required string ProductHash { get; init; }
    public required string Manufacturer { get; init; }

    /// <summary>Minimum allowed temperature in degrees Celsius.</summary>
    public required double TempMinCelsius { get; init; }

    /// <summary>Maximum allowed temperature in degrees Celsius.</summary>
    public required double TempMaxCelsius { get; init; }

    /// <summary>Maximum allowed relative humidity percentage.</summary>
    public required double HumidityMaxPercent { get; init; }

    /// <summary>
    /// Maximum allowed shock in g-force before triggering a ShockEvent breach.
    /// Null means shock monitoring is disabled for this shipment.
    /// </summary>
    public double? ShockThresholdGForce { get; init; }

    /// <summary>
    /// Maximum gap between readings (in seconds) before a CustodyGap breach
    /// is triggered.
    /// </summary>
    public int MaxReadingGapSeconds { get; init; } = 600;

    /// <summary>
    /// Product-specific MKT activation energy (kJ/mol), used in the
    /// Arrhenius MKT calculation. Default 83.14 kJ/mol is standard for
    /// most pharmaceutical products per USP guidelines.
    /// </summary>
    public double MktActivationEnergyKJ { get; init; } = 83.14;
}
