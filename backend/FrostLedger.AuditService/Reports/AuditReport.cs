using FrostLedger.Common.Models;

namespace FrostLedger.AuditService.Reports;

/// <summary>
/// Full audit report for a shipment, combining on-chain commitments
/// (fetched from Soroban contracts) with off-chain readings (from PostgreSQL).
///
/// This report is what a pharmaceutical manufacturer, logistics company,
/// or regulatory inspector receives. It is generated as:
///   - A signed JSON document (machine-readable)
///   - A PDF (human-readable, QuestPDF)
///
/// The on-chain data proves the report has not been fabricated post-hoc.
/// Any individual reading can be verified by computing its Merkle proof
/// against the committed root.
/// </summary>
public sealed record AuditReport
{
    // ── Identity ──────────────────────────────────────────────────────────────

    public required string ReportId { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public required string GeneratedBy { get; init; }

    // ── Shipment summary ──────────────────────────────────────────────────────

    public required string ShipmentId { get; init; }
    public required string ProductHash { get; init; }
    public required string Manufacturer { get; init; }
    public required DateTimeOffset ShipmentCreatedAt { get; init; }
    public required string ShipmentStatus { get; init; }

    // ── Temperature bounds ────────────────────────────────────────────────────

    public required double TempMinCelsius { get; init; }
    public required double TempMaxCelsius { get; init; }
    public required double HumidityMaxPercent { get; init; }

    // ── Journey statistics ────────────────────────────────────────────────────

    public required double OverallMinTempCelsius { get; init; }
    public required double OverallMaxTempCelsius { get; init; }
    public required double MeanKineticTemperatureCelsius { get; init; }
    public required int TotalReadingCount { get; init; }
    public required int TotalBatchCount { get; init; }

    // ── Custody chain ─────────────────────────────────────────────────────────

    public required IReadOnlyList<CustodyLeg> CustodyLegs { get; init; }

    // ── Breaches ──────────────────────────────────────────────────────────────

    public required IReadOnlyList<BreachSummary> Breaches { get; init; }
    public bool IsIntact => Breaches.Count == 0;

    // ── On-chain proof ────────────────────────────────────────────────────────

    /// <summary>
    /// All batch IDs committed to ConditionPassport for this shipment.
    /// Any individual reading can be verified against these roots.
    /// </summary>
    public required IReadOnlyList<BatchProofEntry> BatchProofs { get; init; }

    /// <summary>
    /// SHA-256 of this JSON report, signed by the backend operator key.
    /// Stored on-chain for tamper-evidence.
    /// </summary>
    public string? ReportHash { get; init; }
    public string? OperatorSignature { get; init; }
}

public sealed record CustodyLeg
{
    public required string HandoffId { get; init; }
    public required string From { get; init; }
    public required string To { get; init; }
    public required string ConditionRoot { get; init; }
    public required DateTimeOffset InitiatedAt { get; init; }
    public required DateTimeOffset? AcceptedAt { get; init; }
    public required string Status { get; init; }
}

public sealed record BreachSummary
{
    public required string BreachId { get; init; }
    public required string BreachType { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }
    public required int DurationSeconds { get; init; }
    public required double MaxDeviationCelsius { get; init; }
    public required string Status { get; init; }
    public required string EvidenceHash { get; init; }
}

public sealed record BatchProofEntry
{
    public required string BatchId { get; init; }
    public required string LegId { get; init; }
    public required string MerkleRoot { get; init; }
    public required int ReadingCount { get; init; }
    public required DateTimeOffset PeriodStart { get; init; }
    public required DateTimeOffset PeriodEnd { get; init; }
    public required bool AnomalyFlagged { get; init; }
}
