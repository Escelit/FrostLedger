using FrostLedger.Common.Models;

namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Unified persistence contract for FrostLedger shipments, raw sensor readings,
/// committed Merkle batches, custody legs, breaches, and registered IoT device keys.
/// </summary>
public interface IFrostLedgerStore : IReadingRepository
{
    void SaveShipment(ShipmentRecord record);
    ShipmentRecord? GetShipment(string shipmentId);

    void RecordBatch(CommittedBatchRecord batch);
    CommittedBatchRecord? GetBatch(string batchId);
    IReadOnlyList<CommittedBatchRecord> GetBatchesForShipment(string shipmentId);

    void RecordCustodyLeg(CustodyLegRecord leg);
    IReadOnlyList<CustodyLegRecord> GetCustodyLegs(string shipmentId);

    void RecordBreach(BreachEvent breach);
    IReadOnlyList<BreachEvent> GetBreaches(string shipmentId);

    void RegisterDevice(string deviceId, string publicKeyBase64);
    Task<string?> GetDevicePublicKeyAsync(string deviceId, CancellationToken ct);
}
