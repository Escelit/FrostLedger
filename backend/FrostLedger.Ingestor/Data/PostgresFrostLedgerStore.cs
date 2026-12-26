using FrostLedger.Common.Models;
using FrostLedger.Ingestor.Services;
using Microsoft.EntityFrameworkCore;

namespace FrostLedger.Ingestor.Data;

/// <summary>
/// PostgreSQL-backed <see cref="IFrostLedgerStore"/> using
/// <see cref="IDbContextFactory{FrostLedgerDbContext}"/> for thread-safe
/// usage from singleton background services and scoped API requests.
/// </summary>
public sealed class PostgresFrostLedgerStore : IFrostLedgerStore
{
    private readonly IDbContextFactory<FrostLedgerDbContext> _factory;

    public PostgresFrostLedgerStore(IDbContextFactory<FrostLedgerDbContext> factory)
    {
        _factory = factory;
    }

    public async Task SaveReadingsAsync(
        string batchId,
        IEnumerable<SensorReading> readings,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entities = readings.Select(r => new SensorReadingEntity
        {
            ReadingId = r.ReadingId,
            BatchId = batchId,
            ShipmentId = r.ShipmentId,
            LegId = r.LegId,
            DeviceId = r.DeviceId,
            Timestamp = r.Timestamp,
            TemperatureCelsius = r.TemperatureCelsius,
            HumidityPercent = r.HumidityPercent,
            DeviceSignatureBase64 = r.DeviceSignatureBase64
        });
        await db.SensorReadings.AddRangeAsync(entities, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<SensorReading>> GetReadingsForBatchAsync(
        string batchId,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.SensorReadings
            .AsNoTracking()
            .Where(r => r.BatchId == batchId)
            .OrderBy(r => r.Timestamp)
            .ToListAsync(ct);

        return rows.Select(MapReading).ToList();
    }

    public async Task<IReadOnlyList<SensorReading>> GetReadingsForShipmentAsync(
        string shipmentId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var query = db.SensorReadings
            .AsNoTracking()
            .Where(r => r.ShipmentId == shipmentId);

        if (from.HasValue)
            query = query.Where(r => r.Timestamp >= from.Value);
        if (to.HasValue)
            query = query.Where(r => r.Timestamp <= to.Value);

        var rows = await query.OrderBy(r => r.Timestamp).ToListAsync(ct);
        return rows.Select(MapReading).ToList();
    }

    public void SaveShipment(ShipmentRecord record)
    {
        using var db = _factory.CreateDbContext();
        var existing = db.Shipments.Find(record.Config.ShipmentId);
        if (existing is null)
        {
            db.Shipments.Add(new ShipmentEntity
            {
                ShipmentId = record.Config.ShipmentId,
                ProductHash = record.Config.ProductHash,
                Manufacturer = record.Config.Manufacturer,
                CurrentCustodian = record.CurrentCustodian,
                Status = record.Status,
                TempMinCelsius = record.Config.TempMinCelsius,
                TempMaxCelsius = record.Config.TempMaxCelsius,
                HumidityMaxPercent = record.Config.HumidityMaxPercent,
                MktActivationEnergyKJ = record.Config.MktActivationEnergyKJ,
                MaxReadingGapSeconds = record.Config.MaxReadingGapSeconds,
                BreachCount = record.BreachCount,
                CreatedAt = record.CreatedAt,
                TransactionHash = record.TransactionHash
            });
        }
        else
        {
            existing.CurrentCustodian = record.CurrentCustodian;
            existing.Status = record.Status;
            existing.BreachCount = record.BreachCount;
        }
        db.SaveChanges();
    }

    public ShipmentRecord? GetShipment(string shipmentId)
    {
        using var db = _factory.CreateDbContext();
        var e = db.Shipments.AsNoTracking().FirstOrDefault(x => x.ShipmentId == shipmentId);
        if (e is null) return null;

        return new ShipmentRecord
        {
            Config = new ShipmentConfig
            {
                ShipmentId = e.ShipmentId,
                ProductHash = e.ProductHash,
                Manufacturer = e.Manufacturer,
                TempMinCelsius = e.TempMinCelsius,
                TempMaxCelsius = e.TempMaxCelsius,
                HumidityMaxPercent = e.HumidityMaxPercent,
                MktActivationEnergyKJ = e.MktActivationEnergyKJ,
                MaxReadingGapSeconds = e.MaxReadingGapSeconds
            },
            CurrentCustodian = e.CurrentCustodian,
            Status = e.Status,
            BreachCount = e.BreachCount,
            CreatedAt = e.CreatedAt,
            TransactionHash = e.TransactionHash
        };
    }

    public void RecordBatch(CommittedBatchRecord batch)
    {
        using var db = _factory.CreateDbContext();
        db.CommittedBatches.Add(new CommittedBatchEntity
        {
            BatchId = batch.BatchId,
            ShipmentId = batch.ShipmentId,
            LegId = batch.LegId,
            MerkleRootHex = batch.MerkleRootHex,
            ReadingCount = batch.ReadingCount,
            MinTempDeciDegrees = batch.MinTempDeciDegrees,
            MaxTempDeciDegrees = batch.MaxTempDeciDegrees,
            PeriodStart = batch.PeriodStart,
            PeriodEnd = batch.PeriodEnd,
            AnomalyFlagged = batch.AnomalyFlagged,
            TransactionHash = batch.TransactionHash
        });
        db.SaveChanges();
    }

    public CommittedBatchRecord? GetBatch(string batchId)
    {
        using var db = _factory.CreateDbContext();
        var e = db.CommittedBatches.AsNoTracking().FirstOrDefault(x => x.BatchId == batchId);
        return e is null ? null : MapBatch(e);
    }

    public IReadOnlyList<CommittedBatchRecord> GetBatchesForShipment(string shipmentId)
    {
        using var db = _factory.CreateDbContext();
        return db.CommittedBatches
            .AsNoTracking()
            .Where(b => b.ShipmentId == shipmentId)
            .OrderBy(b => b.PeriodStart)
            .AsEnumerable()
            .Select(MapBatch)
            .ToList();
    }

    public void RecordCustodyLeg(CustodyLegRecord leg)
    {
        using var db = _factory.CreateDbContext();
        db.CustodyLegs.Add(new CustodyLegEntity
        {
            HandoffId = leg.HandoffId,
            ShipmentId = leg.ShipmentId,
            From = leg.From,
            To = leg.To,
            ConditionRoot = leg.ConditionRoot,
            InitiatedAt = leg.InitiatedAt,
            AcceptedAt = leg.AcceptedAt,
            Status = leg.Status
        });

        if (leg.Status == "Accepted")
        {
            var shipment = db.Shipments.Find(leg.ShipmentId);
            if (shipment is not null)
            {
                shipment.CurrentCustodian = leg.To;
                shipment.Status = "InTransit";
            }
        }
        db.SaveChanges();
    }

    public IReadOnlyList<CustodyLegRecord> GetCustodyLegs(string shipmentId)
    {
        using var db = _factory.CreateDbContext();
        return db.CustodyLegs
            .AsNoTracking()
            .Where(l => l.ShipmentId == shipmentId)
            .OrderBy(l => l.InitiatedAt)
            .Select(l => new CustodyLegRecord
            {
                HandoffId = l.HandoffId,
                ShipmentId = l.ShipmentId,
                From = l.From,
                To = l.To,
                ConditionRoot = l.ConditionRoot,
                InitiatedAt = l.InitiatedAt,
                AcceptedAt = l.AcceptedAt,
                Status = l.Status
            })
            .ToList();
    }

    public void RecordBreach(BreachEvent breach)
    {
        using var db = _factory.CreateDbContext();
        db.Breaches.Add(new BreachEntity
        {
            BreachId = breach.BreachId,
            ShipmentId = breach.ShipmentId,
            LegId = breach.LegId,
            BreachType = breach.BreachType.ToString(),
            StartedAt = breach.StartedAt,
            EndedAt = breach.EndedAt,
            MaxDeviation = breach.MaxDeviation,
            EvidenceHash = breach.EvidenceHash,
            ConfidenceScore = breach.ConfidenceScore
        });

        var shipment = db.Shipments.Find(breach.ShipmentId);
        if (shipment is not null)
        {
            shipment.Status = "Breached";
            shipment.BreachCount += 1;
        }
        db.SaveChanges();
    }

    public IReadOnlyList<BreachEvent> GetBreaches(string shipmentId)
    {
        using var db = _factory.CreateDbContext();
        return db.Breaches
            .AsNoTracking()
            .Where(b => b.ShipmentId == shipmentId)
            .OrderBy(b => b.StartedAt)
            .AsEnumerable()
            .Select(b => new BreachEvent
            {
                BreachId = b.BreachId,
                ShipmentId = b.ShipmentId,
                LegId = b.LegId,
                BreachType = Enum.Parse<BreachType>(b.BreachType),
                StartedAt = b.StartedAt,
                EndedAt = b.EndedAt,
                MaxDeviation = b.MaxDeviation,
                EvidenceHash = b.EvidenceHash,
                ConfidenceScore = b.ConfidenceScore
            })
            .ToList();
    }

    public void RegisterDevice(string deviceId, string publicKeyBase64)
    {
        using var db = _factory.CreateDbContext();
        var existing = db.DeviceKeys.Find(deviceId);
        if (existing is null)
        {
            db.DeviceKeys.Add(new DeviceKeyEntity
            {
                DeviceId = deviceId,
                PublicKeyBase64 = publicKeyBase64,
                RegisteredAt = DateTimeOffset.UtcNow
            });
        }
        else
        {
            existing.PublicKeyBase64 = publicKeyBase64;
        }
        db.SaveChanges();
    }

    public async Task<string?> GetDevicePublicKeyAsync(string deviceId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entity = await db.DeviceKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.DeviceId == deviceId, ct);
        return entity?.PublicKeyBase64;
    }

    private static SensorReading MapReading(SensorReadingEntity r) => new()
    {
        ReadingId = r.ReadingId,
        ShipmentId = r.ShipmentId,
        LegId = r.LegId,
        DeviceId = r.DeviceId,
        Timestamp = r.Timestamp,
        TemperatureCelsius = r.TemperatureCelsius,
        HumidityPercent = r.HumidityPercent,
        DeviceSignatureBase64 = r.DeviceSignatureBase64
    };

    private static CommittedBatchRecord MapBatch(CommittedBatchEntity b) => new()
    {
        BatchId = b.BatchId,
        ShipmentId = b.ShipmentId,
        LegId = b.LegId,
        MerkleRootHex = b.MerkleRootHex,
        ReadingCount = b.ReadingCount,
        MinTempDeciDegrees = b.MinTempDeciDegrees,
        MaxTempDeciDegrees = b.MaxTempDeciDegrees,
        PeriodStart = b.PeriodStart,
        PeriodEnd = b.PeriodEnd,
        AnomalyFlagged = b.AnomalyFlagged,
        TransactionHash = b.TransactionHash
    };
}
