using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FrostLedger.Common.Mkt;
using FrostLedger.Common.Models;

namespace FrostLedger.AuditService.Reports;

/// <summary>
/// Builds regulatory <see cref="AuditReport"/> instances from on-chain
/// commitments and off-chain sensor readings, including Arrhenius MKT and
/// a deterministic SHA-256 <see cref="AuditReport.ReportHash"/>.
/// </summary>
public sealed class AuditReportGenerator
{
    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public AuditReport Generate(AuditReportInput input, DateTimeOffset? generatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        var readings = input.Readings;
        var minTemp = readings.Count > 0 ? readings.Min(r => r.TemperatureCelsius) : 0.0;
        var maxTemp = readings.Count > 0 ? readings.Max(r => r.TemperatureCelsius) : 0.0;

        var mkt = readings.Count switch
        {
            0 => 0.0,
            1 => readings[0].TemperatureCelsius,
            _ => MeanKineticTemperature.CalculateFromReadings(
                readings, input.Config.MktActivationEnergyKJ),
        };

        var unsigned = new AuditReport
        {
            ReportId = input.ReportId ?? Guid.NewGuid().ToString("N"),
            GeneratedAt = generatedAt ?? DateTimeOffset.UtcNow,
            GeneratedBy = input.GeneratedBy,
            ShipmentId = input.Config.ShipmentId,
            ProductHash = input.Config.ProductHash,
            Manufacturer = input.Config.Manufacturer,
            ShipmentCreatedAt = input.ShipmentCreatedAt,
            ShipmentStatus = input.ShipmentStatus,
            TempMinCelsius = input.Config.TempMinCelsius,
            TempMaxCelsius = input.Config.TempMaxCelsius,
            HumidityMaxPercent = input.Config.HumidityMaxPercent,
            OverallMinTempCelsius = minTemp,
            OverallMaxTempCelsius = maxTemp,
            MeanKineticTemperatureCelsius = Math.Round(mkt, 4),
            TotalReadingCount = readings.Count,
            TotalBatchCount = input.BatchProofs.Count,
            CustodyLegs = input.CustodyLegs,
            Breaches = input.Breaches,
            BatchProofs = input.BatchProofs,
        };

        var hash = ComputeReportHash(unsigned);
        return unsigned with { ReportHash = hash };
    }

    public static string ComputeReportHash(AuditReport report)
    {
        var normalized = report with { ReportHash = null, OperatorSignature = null };
        var json = JsonSerializer.Serialize(normalized, CanonicalJsonOptions);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static bool VerifyReportHash(AuditReport report)
    {
        if (string.IsNullOrWhiteSpace(report.ReportHash))
            return false;

        var expected = ComputeReportHash(report);
        return string.Equals(expected, report.ReportHash, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record AuditReportInput
{
    public string? ReportId { get; init; }
    public required string GeneratedBy { get; init; }
    public required ShipmentConfig Config { get; init; }
    public required DateTimeOffset ShipmentCreatedAt { get; init; }
    public required string ShipmentStatus { get; init; }
    public required IReadOnlyList<SensorReading> Readings { get; init; }
    public required IReadOnlyList<CustodyLeg> CustodyLegs { get; init; }
    public required IReadOnlyList<BreachSummary> Breaches { get; init; }
    public required IReadOnlyList<BatchProofEntry> BatchProofs { get; init; }
}
