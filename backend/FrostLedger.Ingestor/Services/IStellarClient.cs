namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Abstraction over Stellar Horizon / Soroban RPC calls.
/// The concrete implementation uses the stellar-dotnet-sdk.
/// A mock implementation is used in tests.
/// </summary>
public interface IStellarClient
{
    Task CommitBatchAsync(BatchCommitRequest request, CancellationToken ct);
    Task ReportBreachAsync(BreachReportRequest request, CancellationToken ct);
    Task UpdateMktAsync(string shipmentId, int mktDeciDegrees, CancellationToken ct);
}

public sealed record BatchCommitRequest
{
    public required string BatchId { get; init; }
    public required string ShipmentId { get; init; }
    public required string LegId { get; init; }
    public required byte[] MerkleRoot { get; init; }
    public required uint ReadingCount { get; init; }
    public required int MinTempDeciDegrees { get; init; }
    public required int MaxTempDeciDegrees { get; init; }
    public required uint MinHumidityDeciPercent { get; init; }
    public required uint MaxHumidityDeciPercent { get; init; }
    public required ulong PeriodStart { get; init; }
    public required ulong PeriodEnd { get; init; }
    public required bool AnomalyFlagged { get; init; }
}

public sealed record BreachReportRequest
{
    public required string BreachId { get; init; }
    public required string ShipmentId { get; init; }
    public required string LegId { get; init; }
    public required string BreachType { get; init; }
    public required uint DurationSeconds { get; init; }
    public required int MaxDeviationDeciDegrees { get; init; }
    public required byte[] EvidenceHash { get; init; }
}
