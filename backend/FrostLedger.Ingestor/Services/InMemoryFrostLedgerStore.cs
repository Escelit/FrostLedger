using System.Collections.Concurrent;
using FrostLedger.Common.Models;

namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Thread-safe in-memory store for raw sensor readings, committed Merkle batches,
/// shipment configurations, custody legs, and breach records.
/// </summary>
public sealed class InMemoryFrostLedgerStore : IFrostLedgerStore
{
    private readonly ConcurrentDictionary<string, List<SensorReading>> _batchReadings = new();
    private readonly ConcurrentDictionary<string, List<SensorReading>> _shipmentReadings = new();
    private readonly ConcurrentDictionary<string, ShipmentRecord> _shipments = new();
    private readonly ConcurrentDictionary<string, List<CommittedBatchRecord>> _shipmentBatches = new();
    private readonly ConcurrentDictionary<string, CommittedBatchRecord> _batchesById = new();
    private readonly ConcurrentDictionary<string, List<CustodyLegRecord>> _custodyLegs = new();
    private readonly ConcurrentDictionary<string, List<BreachEvent>> _breaches = new();
    private readonly ConcurrentDictionary<string, string> _deviceKeys = new();

    public Task SaveReadingsAsync(
        string batchId,
        IEnumerable<SensorReading> readings,
        CancellationToken ct)
    {
        var list = readings.ToList();
        _batchReadings[batchId] = list;

        foreach (var group in list.GroupBy(r => r.ShipmentId))
        {
            var bag = _shipmentReadings.GetOrAdd(group.Key, _ => []);
            lock (bag)
            {
                bag.AddRange(group);
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SensorReading>> GetReadingsForBatchAsync(
        string batchId,
        CancellationToken ct)
    {
        IReadOnlyList<SensorReading> result = _batchReadings.TryGetValue(batchId, out var list)
            ? list.ToList()
            : [];
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<SensorReading>> GetReadingsForShipmentAsync(
        string shipmentId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken ct)
    {
        if (!_shipmentReadings.TryGetValue(shipmentId, out var list))
            return Task.FromResult<IReadOnlyList<SensorReading>>([]);

        List<SensorReading> snapshot;
        lock (list)
        {
            snapshot = list
                .Where(r => (!from.HasValue || r.Timestamp >= from.Value) &&
                            (!to.HasValue || r.Timestamp <= to.Value))
                .OrderBy(r => r.Timestamp)
                .ToList();
        }

        return Task.FromResult<IReadOnlyList<SensorReading>>(snapshot);
    }

    public void SaveShipment(ShipmentRecord record)
    {
        _shipments[record.Config.ShipmentId] = record;
    }

    public ShipmentRecord? GetShipment(string shipmentId) =>
        _shipments.TryGetValue(shipmentId, out var record) ? record : null;

    public void RecordBatch(CommittedBatchRecord batch)
    {
        _batchesById[batch.BatchId] = batch;
        var list = _shipmentBatches.GetOrAdd(batch.ShipmentId, _ => []);
        lock (list)
        {
            list.Add(batch);
        }
    }

    public CommittedBatchRecord? GetBatch(string batchId) =>
        _batchesById.TryGetValue(batchId, out var batch) ? batch : null;

    public IReadOnlyList<CommittedBatchRecord> GetBatchesForShipment(string shipmentId)
    {
        if (!_shipmentBatches.TryGetValue(shipmentId, out var list))
            return [];
        lock (list)
        {
            return list.ToList();
        }
    }

    public void RecordCustodyLeg(CustodyLegRecord leg)
    {
        var list = _custodyLegs.GetOrAdd(leg.ShipmentId, _ => []);
        lock (list)
        {
            list.Add(leg);
        }

        if (_shipments.TryGetValue(leg.ShipmentId, out var shipment) &&
            leg.Status == "Accepted")
        {
            _shipments[leg.ShipmentId] = shipment with
            {
                CurrentCustodian = leg.To,
                Status = "InTransit"
            };
        }
    }

    public IReadOnlyList<CustodyLegRecord> GetCustodyLegs(string shipmentId)
    {
        if (!_custodyLegs.TryGetValue(shipmentId, out var list))
            return [];
        lock (list)
        {
            return list.ToList();
        }
    }

    public void RecordBreach(BreachEvent breach)
    {
        var list = _breaches.GetOrAdd(breach.ShipmentId, _ => []);
        lock (list)
        {
            list.Add(breach);
        }

        if (_shipments.TryGetValue(breach.ShipmentId, out var shipment))
        {
            _shipments[breach.ShipmentId] = shipment with
            {
                Status = "Breached",
                BreachCount = shipment.BreachCount + 1
            };
        }
    }

    public IReadOnlyList<BreachEvent> GetBreaches(string shipmentId)
    {
        if (!_breaches.TryGetValue(shipmentId, out var list))
            return [];
        lock (list)
        {
            return list.ToList();
        }
    }

    public void RegisterDevice(string deviceId, string publicKeyBase64)
    {
        _deviceKeys[deviceId] = publicKeyBase64;
    }

    public Task<string?> GetDevicePublicKeyAsync(string deviceId, CancellationToken ct)
    {
        _deviceKeys.TryGetValue(deviceId, out var key);
        return Task.FromResult(key);
    }
}

public sealed record ShipmentRecord
{
    public required ShipmentConfig Config { get; init; }
    public required string CurrentCustodian { get; init; }
    public required string Status { get; init; }
    public required int BreachCount { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string TransactionHash { get; init; }
}

public sealed record CommittedBatchRecord
{
    public required string BatchId { get; init; }
    public required string ShipmentId { get; init; }
    public required string LegId { get; init; }
    public required string MerkleRootHex { get; init; }
    public required uint ReadingCount { get; init; }
    public required int MinTempDeciDegrees { get; init; }
    public required int MaxTempDeciDegrees { get; init; }
    public required ulong PeriodStart { get; init; }
    public required ulong PeriodEnd { get; init; }
    public required bool AnomalyFlagged { get; init; }
    public required string TransactionHash { get; init; }
}

public sealed record CustodyLegRecord
{
    public required string HandoffId { get; init; }
    public required string ShipmentId { get; init; }
    public required string From { get; init; }
    public required string To { get; init; }
    public required string ConditionRoot { get; init; }
    public required DateTimeOffset InitiatedAt { get; init; }
    public DateTimeOffset? AcceptedAt { get; init; }
    public required string Status { get; init; }
}
