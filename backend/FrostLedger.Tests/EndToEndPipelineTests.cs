using FrostLedger.AnomalyDetector.Detectors;
using FrostLedger.Common.Crypto;
using FrostLedger.Common.Models;
using FrostLedger.Ingestor.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FrostLedger.Tests;

public sealed class EndToEndPipelineTests
{
    [Fact]
    public async Task BatchCommit_WithExcursion_RecordsBatchAndBreachAndVerifiesMerkleProof()
    {
        var store = new InMemoryFrostLedgerStore();
        using var http = new HttpClient();
        var stellar = new SorobanStellarClient(
            http,
            new StellarOptions(),
            store,
            NullLogger<SorobanStellarClient>.Instance);

        var detector = new TemperatureExcursionDetector(NullLogger<TemperatureExcursionDetector>.Instance);
        var evaluator = new AnomalyDetectorEvaluator(detector, store, stellar);

        var batcher = new BatchCommitService(
            NullLogger<BatchCommitService>.Instance,
            stellar,
            store,
            new BatchCommitOptions { WindowSeconds = 300 },
            evaluator);

        const string shipmentId = "SHIP-E2E-001";
        store.SaveShipment(new ShipmentRecord
        {
            Config = new ShipmentConfig
            {
                ShipmentId = shipmentId,
                ProductHash = new string('a', 64),
                Manufacturer = "GMANUFACTURER",
                TempMinCelsius = 2.0,
                TempMaxCelsius = 8.0,
                HumidityMaxPercent = 85.0
            },
            CurrentCustodian = "GMANUFACTURER",
            Status = "Registered",
            BreachCount = 0,
            CreatedAt = DateTimeOffset.UtcNow,
            TransactionHash = "tx0"
        });

        var t0 = DateTimeOffset.UtcNow;
        var readings = new[]
        {
            MakeReading(shipmentId, t0, 4.0),
            MakeReading(shipmentId, t0.AddSeconds(30), 12.5), // excursion
            MakeReading(shipmentId, t0.AddSeconds(60), 4.2),  // closes excursion -> BreachEvent
        };

        foreach (var r in readings)
            batcher.Enqueue(r);

        await batcher.FlushAllAsync(CancellationToken.None);

        var batches = store.GetBatchesForShipment(shipmentId);
        Assert.Single(batches);
        Assert.True(batches[0].AnomalyFlagged);
        Assert.Equal(3u, batches[0].ReadingCount);

        var breaches = store.GetBreaches(shipmentId);
        Assert.Single(breaches);
        Assert.Equal(BreachType.TemperatureExcursion, breaches[0].BreachType);

        // Verify Merkle proof for reading #1 against committed batch root
        var leaves = readings.Select(r => new SensorReadingLeaf(
            r.Timestamp.ToUnixTimeMilliseconds(),
            r.TemperatureDeciDegrees,
            r.HumidityDeciPercent,
            r.DeviceId)).ToList();
        var tree = new MerkleTree(leaves);
        var proof = tree.GetProof(1);

        Assert.True(MerkleTree.Verify(leaves[1], batches[0].MerkleRootHex, proof));
    }

    private static SensorReading MakeReading(string shipmentId, DateTimeOffset ts, double tempC) =>
        new()
        {
            ReadingId = Guid.NewGuid(),
            ShipmentId = shipmentId,
            LegId = "LEG-001",
            DeviceId = "DEV-01",
            Timestamp = ts,
            TemperatureCelsius = tempC,
            HumidityPercent = 55.0,
            DeviceSignatureBase64 = "SIG"
        };
}
