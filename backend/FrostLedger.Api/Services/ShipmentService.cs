using System.Text;
using System.Text.Json;
using FrostLedger.Api.Controllers;
using FrostLedger.AuditService.Reports;
using FrostLedger.Common.Crypto;
using FrostLedger.Common.Mkt;
using FrostLedger.Common.Models;
using FrostLedger.Ingestor.Services;

namespace FrostLedger.Api.Services;

/// <summary>
/// Coordinates shipment registration, condition passport assembly,
/// Merkle proof verification, and regulatory audit report generation.
/// </summary>
public sealed class ShipmentService : IShipmentService
{
    private readonly InMemoryFrostLedgerStore _store;
    private readonly SorobanStellarClient _stellar;
    private readonly AuditReportGenerator _reportGenerator;

    public ShipmentService(
        InMemoryFrostLedgerStore store,
        SorobanStellarClient stellar,
        AuditReportGenerator reportGenerator)
    {
        _store = store;
        _stellar = stellar;
        _reportGenerator = reportGenerator;
    }

    public async Task<CreateShipmentResponse> CreateAsync(
        CreateShipmentRequest request,
        CancellationToken ct)
    {
        var tempMinDeci = (int)Math.Round(request.TempMinCelsius * 10);
        var tempMaxDeci = (int)Math.Round(request.TempMaxCelsius * 10);
        var humidityMaxDeci = (uint)Math.Round(request.HumidityMaxPercent * 10);

        var txHash = await _stellar.CreateShipmentOnChainAsync(
            request.ShipmentId,
            request.ProductHash,
            request.ManufacturerAddress,
            tempMinDeci,
            tempMaxDeci,
            humidityMaxDeci,
            ct);

        var now = DateTimeOffset.UtcNow;
        var config = new ShipmentConfig
        {
            ShipmentId = request.ShipmentId,
            ProductHash = request.ProductHash,
            Manufacturer = request.ManufacturerAddress,
            TempMinCelsius = request.TempMinCelsius,
            TempMaxCelsius = request.TempMaxCelsius,
            HumidityMaxPercent = request.HumidityMaxPercent
        };

        _store.SaveShipment(new ShipmentRecord
        {
            Config = config,
            CurrentCustodian = request.ManufacturerAddress,
            Status = "Registered",
            BreachCount = 0,
            CreatedAt = now,
            TransactionHash = txHash
        });

        return new CreateShipmentResponse
        {
            ShipmentId = request.ShipmentId,
            TransactionHash = txHash,
            CreatedAt = now
        };
    }

    public Task<ShipmentDetailResponse?> GetAsync(string shipmentId, CancellationToken ct)
    {
        var record = _store.GetShipment(shipmentId);
        if (record is null) return Task.FromResult<ShipmentDetailResponse?>(null);

        return Task.FromResult<ShipmentDetailResponse?>(new ShipmentDetailResponse
        {
            ShipmentId = record.Config.ShipmentId,
            Status = record.Status,
            CurrentCustodian = record.CurrentCustodian,
            BreachCount = record.BreachCount,
            CreatedAt = record.CreatedAt
        });
    }

    public async Task<PassportResponse?> GetPassportAsync(string shipmentId, CancellationToken ct)
    {
        var record = _store.GetShipment(shipmentId);
        var batches = _store.GetBatchesForShipment(shipmentId);
        var legs = _store.GetCustodyLegs(shipmentId);
        var breaches = _store.GetBreaches(shipmentId);

        if (record is null && batches.Count == 0 && legs.Count == 0)
            return null;

        var readings = await _store.GetReadingsForShipmentAsync(shipmentId, null, null, ct);
        double? mkt = readings.Count switch
        {
            0 => null,
            1 => Math.Round(readings[0].TemperatureCelsius, 2),
            _ => Math.Round(MeanKineticTemperature.CalculateFromReadings(
                readings, record?.Config.MktActivationEnergyKJ ?? 83.14), 2)
        };

        var isIntact = breaches.Count == 0 && batches.All(b => !b.AnomalyFlagged);

        return new PassportResponse
        {
            ShipmentId = shipmentId,
            CustodyLegs = legs.Select(l => (object)new
            {
                handoffId = l.HandoffId,
                from = l.From,
                to = l.To,
                conditionRoot = l.ConditionRoot,
                initiatedAt = l.InitiatedAt,
                acceptedAt = l.AcceptedAt,
                status = l.Status
            }).ToList(),
            Batches = batches.Select(b => (object)new
            {
                batchId = b.BatchId,
                legId = b.LegId,
                merkleRoot = b.MerkleRootHex,
                readingCount = b.ReadingCount,
                minTempDeciDegrees = b.MinTempDeciDegrees,
                maxTempDeciDegrees = b.MaxTempDeciDegrees,
                periodStart = DateTimeOffset.FromUnixTimeSeconds((long)b.PeriodStart),
                periodEnd = DateTimeOffset.FromUnixTimeSeconds((long)b.PeriodEnd),
                anomalyFlagged = b.AnomalyFlagged
            }).ToList(),
            MktCelsius = mkt,
            IsIntact = isIntact
        };
    }

    public Task<VerifyReadingResponse> VerifyReadingAsync(
        string shipmentId,
        VerifyReadingRequest request,
        CancellationToken ct)
    {
        var batch = _store.GetBatch(request.BatchId);
        if (batch is null || !string.Equals(batch.ShipmentId, shipmentId, StringComparison.Ordinal))
        {
            return Task.FromResult(new VerifyReadingResponse
            {
                IsValid = false,
                CommittedRoot = string.Empty,
                Message = "Batch not found for shipment."
            });
        }

        if (request.ProofHashes.Count != request.ProofDirections.Count)
        {
            return Task.FromResult(new VerifyReadingResponse
            {
                IsValid = false,
                CommittedRoot = batch.MerkleRootHex,
                Message = "ProofHashes and ProofDirections length mismatch."
            });
        }

        var proof = request.ProofHashes
            .Select((hex, i) => (Convert.FromHexString(hex), request.ProofDirections[i]))
            .ToList();

        var leaf = new SensorReadingLeaf(
            request.TimestampUnixMs,
            request.TempDeciDegrees,
            request.HumidityDeciPercent,
            request.DeviceId);

        var isValid = MerkleTree.Verify(leaf, batch.MerkleRootHex, proof);

        return Task.FromResult(new VerifyReadingResponse
        {
            IsValid = isValid,
            CommittedRoot = batch.MerkleRootHex,
            Message = isValid
                ? "Reading verified against committed Merkle root."
                : "Reading failed Merkle proof verification."
        });
    }

    public async Task<(byte[] Bytes, object Json)?> GenerateAuditReportAsync(
        string shipmentId,
        string format,
        CancellationToken ct)
    {
        var record = _store.GetShipment(shipmentId);
        if (record is null) return null;

        var readings = await _store.GetReadingsForShipmentAsync(shipmentId, null, null, ct);
        var batches = _store.GetBatchesForShipment(shipmentId);
        var legs = _store.GetCustodyLegs(shipmentId);
        var breaches = _store.GetBreaches(shipmentId);

        var report = _reportGenerator.Generate(new AuditReportInput
        {
            GeneratedBy = "FrostLedger.Api",
            Config = record.Config,
            ShipmentCreatedAt = record.CreatedAt,
            ShipmentStatus = record.Status,
            Readings = readings,
            CustodyLegs = legs.Select(l => new CustodyLeg
            {
                HandoffId = l.HandoffId,
                From = l.From,
                To = l.To,
                ConditionRoot = l.ConditionRoot,
                InitiatedAt = l.InitiatedAt,
                AcceptedAt = l.AcceptedAt,
                Status = l.Status
            }).ToList(),
            Breaches = breaches.Select(b => new BreachSummary
            {
                BreachId = b.BreachId.ToString("N"),
                BreachType = b.BreachType.ToString(),
                OccurredAt = b.StartedAt,
                DurationSeconds = (int)Math.Round(b.Duration.TotalSeconds),
                MaxDeviationCelsius = b.MaxDeviation,
                Status = "Reported",
                EvidenceHash = b.EvidenceHash
            }).ToList(),
            BatchProofs = batches.Select(b => new BatchProofEntry
            {
                BatchId = b.BatchId,
                LegId = b.LegId,
                MerkleRoot = b.MerkleRootHex,
                ReadingCount = (int)b.ReadingCount,
                PeriodStart = DateTimeOffset.FromUnixTimeSeconds((long)b.PeriodStart),
                PeriodEnd = DateTimeOffset.FromUnixTimeSeconds((long)b.PeriodEnd),
                AnomalyFlagged = b.AnomalyFlagged
            }).ToList()
        });

        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(report));
        return (jsonBytes, report);
    }

    public IReadOnlyList<object> GetBreaches(string shipmentId)
    {
        return _store.GetBreaches(shipmentId)
            .Select(b => (object)new
            {
                breachId = b.BreachId.ToString("N"),
                breachType = b.BreachType.ToString(),
                occurredAt = b.StartedAt,
                durationSeconds = (int)Math.Round(b.Duration.TotalSeconds),
                maxDeviationCelsius = b.MaxDeviation,
                status = "Reported",
                evidenceHash = b.EvidenceHash
            })
            .ToList();
    }
}
