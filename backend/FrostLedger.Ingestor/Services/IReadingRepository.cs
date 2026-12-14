using FrostLedger.Common.Models;

namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Persists raw sensor readings to PostgreSQL.
/// The on-chain ConditionPassport stores only Merkle roots.
/// Full readings are stored here for audit exports and dispute evidence.
/// </summary>
public interface IReadingRepository
{
    Task SaveReadingsAsync(
        string batchId,
        IEnumerable<SensorReading> readings,
        CancellationToken ct);

    Task<IReadOnlyList<SensorReading>> GetReadingsForBatchAsync(
        string batchId,
        CancellationToken ct);

    Task<IReadOnlyList<SensorReading>> GetReadingsForShipmentAsync(
        string shipmentId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken ct);
}
