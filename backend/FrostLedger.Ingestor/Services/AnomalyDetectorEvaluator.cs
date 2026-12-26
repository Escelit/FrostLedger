using System.Security.Cryptography;
using System.Text;
using FrostLedger.AnomalyDetector.Detectors;
using FrostLedger.Common.Models;

namespace FrostLedger.Ingestor.Services;

/// <summary>
/// Evaluates each batch of sensor readings with <see cref="TemperatureExcursionDetector"/>,
/// records detected breaches in <see cref="InMemoryFrostLedgerStore"/>, and submits them
/// to the <c>BreachOracle</c> Soroban contract via <see cref="IStellarClient"/>.
/// </summary>
public sealed class AnomalyDetectorEvaluator : IBatchAnomalyEvaluator
{
    private readonly TemperatureExcursionDetector _detector;
    private readonly InMemoryFrostLedgerStore _store;
    private readonly IStellarClient _stellar;

    public AnomalyDetectorEvaluator(
        TemperatureExcursionDetector detector,
        InMemoryFrostLedgerStore store,
        IStellarClient stellar)
    {
        _detector = detector;
        _store = store;
        _stellar = stellar;
    }

    public async Task<bool> HasAnomaliesAsync(
        string shipmentId,
        IReadOnlyList<SensorReading> readings,
        CancellationToken ct)
    {
        var shipment = _store.GetShipment(shipmentId);
        var config = shipment?.Config ?? new ShipmentConfig
        {
            ShipmentId = shipmentId,
            ProductHash = string.Empty,
            Manufacturer = string.Empty,
            TempMinCelsius = 2.0,
            TempMaxCelsius = 8.0,
            HumidityMaxPercent = 85.0
        };

        var anyBreach = false;
        foreach (var reading in readings.OrderBy(r => r.Timestamp))
        {
            var events = _detector.Analyse(reading, config);
            foreach (var ev in events)
            {
                anyBreach = true;
                _store.RecordBreach(ev);

                var evidenceHash = SHA256.HashData(
                    Encoding.UTF8.GetBytes($"{ev.BreachId}:{ev.ShipmentId}:{ev.StartedAt:O}"));

                await _stellar.ReportBreachAsync(new BreachReportRequest
                {
                    BreachId = ev.BreachId.ToString("N"),
                    ShipmentId = ev.ShipmentId,
                    LegId = ev.LegId,
                    BreachType = ev.BreachType.ToString(),
                    DurationSeconds = (uint)Math.Max(0, ev.Duration.TotalSeconds),
                    MaxDeviationDeciDegrees = (int)Math.Round(ev.MaxDeviation * 10),
                    EvidenceHash = evidenceHash
                }, ct);
            }
        }

        return anyBreach;
    }
}
