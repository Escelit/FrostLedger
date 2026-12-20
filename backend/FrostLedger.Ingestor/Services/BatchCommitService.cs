using FrostLedger.Common.Crypto;
using FrostLedger.Common.Models;
using Microsoft.Extensions.Logging;

namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Accumulates sensor readings into time-based windows, builds a Merkle
/// tree for each window, and submits the root to the ConditionPassport
/// Soroban contract via the Stellar SDK.
///
/// Batch window: configurable, default 300 seconds (5 minutes).
/// At the end of each window the service:
///   1. Builds the Merkle tree.
///   2. Computes summary statistics (min/max temp, min/max humidity).
///   3. Checks with AnomalyDetector whether any reading was flagged.
///   4. Calls StellarClient.CommitBatch() to submit the root on-chain.
///   5. Persists the full reading set to PostgreSQL for audit exports.
/// </summary>
/// <summary>
/// Optional hook to evaluate a batch of readings for anomalies before committing on-chain.
/// </summary>
public interface IBatchAnomalyEvaluator
{
    Task<bool> HasAnomaliesAsync(
        string shipmentId,
        IReadOnlyList<SensorReading> readings,
        CancellationToken ct);
}

public sealed class BatchCommitService
{
    private readonly ILogger<BatchCommitService> _logger;
    private readonly IStellarClient _stellar;
    private readonly IReadingRepository _repository;
    private readonly BatchCommitOptions _options;
    private readonly IBatchAnomalyEvaluator? _anomalyEvaluator;

    // Buffer: shipmentId → buffered readings and whether any were flagged upstream
    private readonly Dictionary<string, BufferedWindow> _buffer = new();
    private readonly Lock _lock = new();

    public BatchCommitService(
        ILogger<BatchCommitService> logger,
        IStellarClient stellar,
        IReadingRepository repository,
        BatchCommitOptions options,
        IBatchAnomalyEvaluator? anomalyEvaluator = null)
    {
        _logger = logger;
        _stellar = stellar;
        _repository = repository;
        _options = options;
        _anomalyEvaluator = anomalyEvaluator;
    }

    /// <summary>Add a validated reading to the current window buffer.</summary>
    public void Enqueue(SensorReading reading, bool anomalyFlagged = false)
    {
        lock (_lock)
        {
            if (!_buffer.TryGetValue(reading.ShipmentId, out var window))
            {
                window = new BufferedWindow();
                _buffer[reading.ShipmentId] = window;
            }
            window.Readings.Add(reading);
            if (anomalyFlagged)
                window.AnomalyFlagged = true;
        }
    }

    /// <summary>
    /// Flush all buffered windows. Called by the background timer every
    /// <see cref="BatchCommitOptions.WindowSeconds"/> seconds.
    /// </summary>
    public async Task FlushAllAsync(CancellationToken ct)
    {
        Dictionary<string, BufferedWindow> snapshot;
        lock (_lock)
        {
            snapshot = new Dictionary<string, BufferedWindow>(_buffer);
            _buffer.Clear();
        }

        foreach (var (shipmentId, window) in snapshot)
        {
            if (window.Readings.Count == 0) continue;
            await CommitBatchAsync(shipmentId, window.Readings, window.AnomalyFlagged, ct);
        }
    }

    private async Task CommitBatchAsync(
        string shipmentId,
        List<SensorReading> readings,
        bool flaggedInBuffer,
        CancellationToken ct)
    {
        try
        {
            var leaves = readings
                .Select(r => new SensorReadingLeaf(
                    r.Timestamp.ToUnixTimeMilliseconds(),
                    r.TemperatureDeciDegrees,
                    r.HumidityDeciPercent,
                    r.DeviceId))
                .ToList();

            var tree = new MerkleTree(leaves);

            var minTemp = readings.Min(r => r.TemperatureDeciDegrees);
            var maxTemp = readings.Max(r => r.TemperatureDeciDegrees);
            var minHum  = readings.Min(r => r.HumidityDeciPercent);
            var maxHum  = readings.Max(r => r.HumidityDeciPercent);
            var start   = readings.Min(r => r.Timestamp).ToUnixTimeSeconds();
            var end     = readings.Max(r => r.Timestamp).ToUnixTimeSeconds();
            var legId   = readings.First().LegId;

            var anyFlagged = flaggedInBuffer ||
                (_anomalyEvaluator is not null &&
                 await _anomalyEvaluator.HasAnomaliesAsync(shipmentId, readings, ct));

            var batchId = ComputeBatchId(shipmentId, legId, start);

            _logger.LogInformation(
                "Committing batch {BatchId} for shipment {ShipmentId}: {Count} readings, root {Root}",
                batchId, shipmentId, readings.Count, tree.RootHex);

            await _stellar.CommitBatchAsync(new BatchCommitRequest
            {
                BatchId   = batchId,
                ShipmentId = shipmentId,
                LegId      = legId,
                MerkleRoot = tree.Root,
                ReadingCount = (uint)readings.Count,
                MinTempDeciDegrees  = minTemp,
                MaxTempDeciDegrees  = maxTemp,
                MinHumidityDeciPercent = (uint)minHum,
                MaxHumidityDeciPercent = (uint)maxHum,
                PeriodStart   = (ulong)start,
                PeriodEnd     = (ulong)end,
                AnomalyFlagged = anyFlagged,
            }, ct);

            await _repository.SaveReadingsAsync(batchId, readings, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to commit batch for shipment {ShipmentId}", shipmentId);
            // Re-enqueue on failure so readings are not lost
            lock (_lock)
            {
                if (!_buffer.TryGetValue(shipmentId, out var existing))
                {
                    existing = new BufferedWindow();
                    _buffer[shipmentId] = existing;
                }
                existing.Readings.InsertRange(0, readings);
                if (flaggedInBuffer)
                    existing.AnomalyFlagged = true;
            }
        }
    }

    private sealed class BufferedWindow
    {
        public List<SensorReading> Readings { get; } = [];
        public bool AnomalyFlagged { get; set; }
    }

    private static string ComputeBatchId(string shipmentId, string legId, long periodStart)
    {
        var raw = System.Text.Encoding.UTF8.GetBytes($"{shipmentId}:{legId}:{periodStart}");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw))
                      .ToLowerInvariant();
    }
}

public sealed record BatchCommitOptions
{
    public int WindowSeconds { get; init; } = 300;
}
