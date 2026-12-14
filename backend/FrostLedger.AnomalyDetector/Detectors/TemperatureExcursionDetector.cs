using FrostLedger.Common.Models;
using Microsoft.Extensions.Logging;

namespace FrostLedger.AnomalyDetector.Detectors;

/// <summary>
/// Detects temperature excursions in a stream of sensor readings.
///
/// An excursion is defined as one or more consecutive readings outside
/// the shipment's allowed [TempMinCelsius, TempMaxCelsius] range.
///
/// The detector also applies three heuristic rules:
///
/// 1. <b>Predictive warning</b>: if the temperature trend (linear regression
///    over the last <see cref="TrendWindowSize"/> readings) projects to exit
///    the allowed range within <see cref="PredictiveLeadSeconds"/> seconds,
///    a warning event is raised before an actual breach occurs.
///
/// 2. <b>Sensor flatline</b>: if the last <see cref="FlatlineWindowSize"/>
///    readings are identical to 3 decimal places, a SensorTamper event is
///    raised (real sensors always have micro-noise).
///
/// 3. <b>Gap detection</b>: if the time between consecutive readings exceeds
///    <see cref="ShipmentConfig.MaxReadingGapSeconds"/>, a CustodyGap event
///    is raised.
/// </summary>
public sealed class TemperatureExcursionDetector
{
    private readonly ILogger<TemperatureExcursionDetector> _logger;

    // Sliding window of recent readings for trend analysis
    private readonly Queue<SensorReading> _window = new();

    private SensorReading? _excursionStart;
    private double _excursionPeakDeviation;

    public const int TrendWindowSize = 10;
    public const int FlatlineWindowSize = 5;
    public const int PredictiveLeadSeconds = 300; // 5 minutes

    public TemperatureExcursionDetector(ILogger<TemperatureExcursionDetector> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Analyse a single reading against the shipment config.
    /// Returns zero or more breach/warning events.
    /// </summary>
    public IReadOnlyList<BreachEvent> Analyse(
        SensorReading reading,
        ShipmentConfig config)
    {
        var events = new List<BreachEvent>();

        // Maintain sliding window
        _window.Enqueue(reading);
        if (_window.Count > TrendWindowSize)
            _window.Dequeue();

        // 1. Gap detection
        var prev = _window.Count >= 2
            ? _window.Reverse().Skip(1).First()
            : null;

        if (prev is not null)
        {
            var gapSeconds = (reading.Timestamp - prev.Timestamp).TotalSeconds;
            if (gapSeconds > config.MaxReadingGapSeconds)
            {
                _logger.LogWarning(
                    "Custody gap detected on shipment {ShipmentId}: {Gap:F0}s between readings",
                    config.ShipmentId, gapSeconds);

                events.Add(CreateBreachEvent(
                    reading, config,
                    BreachType.CustodyGap,
                    prev.Timestamp, reading.Timestamp,
                    gapSeconds / 60.0, // deviation = gap in minutes
                    0.95));
            }
        }

        // 2. Sensor flatline detection
        if (_window.Count >= FlatlineWindowSize)
        {
            var recent = _window.TakeLast(FlatlineWindowSize).ToList();
            var allSame = recent.All(r =>
                Math.Abs(r.TemperatureCelsius - recent[0].TemperatureCelsius) < 0.001 &&
                Math.Abs(r.HumidityPercent - recent[0].HumidityPercent) < 0.001);

            if (allSame)
            {
                _logger.LogWarning(
                    "Sensor flatline detected on device {DeviceId} for shipment {ShipmentId}",
                    reading.DeviceId, config.ShipmentId);

                events.Add(CreateBreachEvent(
                    reading, config,
                    BreachType.SensorTamper,
                    recent[0].Timestamp, reading.Timestamp,
                    0, 0.80));
            }
        }

        // 3. Temperature excursion
        var deviation = ComputeDeviation(reading.TemperatureCelsius, config);

        if (deviation > 0)
        {
            if (_excursionStart is null)
            {
                _excursionStart = reading;
                _excursionPeakDeviation = deviation;
                _logger.LogWarning(
                    "Temperature excursion started on shipment {ShipmentId}: {Temp:F2}°C (allowed {Min}–{Max}°C)",
                    config.ShipmentId, reading.TemperatureCelsius,
                    config.TempMinCelsius, config.TempMaxCelsius);
            }
            else
            {
                _excursionPeakDeviation = Math.Max(_excursionPeakDeviation, deviation);
            }
        }
        else if (_excursionStart is not null)
        {
            // Excursion ended
            var duration = reading.Timestamp - _excursionStart.Timestamp;
            _logger.LogInformation(
                "Temperature excursion ended on shipment {ShipmentId}: duration {Duration}, peak deviation {Dev:F2}°C",
                config.ShipmentId, duration, _excursionPeakDeviation);

            events.Add(CreateBreachEvent(
                reading, config,
                BreachType.TemperatureExcursion,
                _excursionStart.Timestamp, reading.Timestamp,
                _excursionPeakDeviation,
                CalculateConfidence(duration, _excursionPeakDeviation)));

            _excursionStart = null;
            _excursionPeakDeviation = 0;
        }

        // 4. Predictive warning (does not create a formal breach, only logs)
        if (_window.Count >= 3)
        {
            var projected = ProjectedTempInSeconds(_window.ToList(), PredictiveLeadSeconds);
            if (projected.HasValue && ComputeDeviation(projected.Value, config) > 0)
            {
                _logger.LogWarning(
                    "PREDICTIVE: Shipment {ShipmentId} projected to breach temperature in {Lead}s. Projected temp: {Temp:F2}°C",
                    config.ShipmentId, PredictiveLeadSeconds, projected.Value);
            }
        }

        return events;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static double ComputeDeviation(double temp, ShipmentConfig config)
    {
        if (temp < config.TempMinCelsius)
            return config.TempMinCelsius - temp;
        if (temp > config.TempMaxCelsius)
            return temp - config.TempMaxCelsius;
        return 0;
    }

    private static double? ProjectedTempInSeconds(
        IReadOnlyList<SensorReading> readings, int leadSeconds)
    {
        if (readings.Count < 2) return null;

        var t0 = readings[0].Timestamp.ToUnixTimeSeconds();
        var n = readings.Count;
        double sumX = 0, sumY = 0, sumXY = 0, sumX2 = 0;

        foreach (var r in readings)
        {
            var x = r.Timestamp.ToUnixTimeSeconds() - t0;
            var y = r.TemperatureCelsius;
            sumX += x; sumY += y; sumXY += x * y; sumX2 += x * x;
        }

        var denom = n * sumX2 - sumX * sumX;
        if (Math.Abs(denom) < 1e-10) return null;

        var slope = (n * sumXY - sumX * sumY) / denom;
        var intercept = (sumY - slope * sumX) / n;

        var xFuture = readings[^1].Timestamp.ToUnixTimeSeconds() - t0 + leadSeconds;
        return slope * xFuture + intercept;
    }

    private static double CalculateConfidence(TimeSpan duration, double peakDeviation)
    {
        // Simple heuristic: longer + larger deviation = higher confidence
        var durationScore = Math.Min(1.0, duration.TotalMinutes / 30.0);
        var deviationScore = Math.Min(1.0, peakDeviation / 5.0);
        return 0.5 + 0.3 * durationScore + 0.2 * deviationScore;
    }

    private static BreachEvent CreateBreachEvent(
        SensorReading reading,
        ShipmentConfig config,
        BreachType breachType,
        DateTimeOffset start,
        DateTimeOffset end,
        double maxDeviation,
        double confidence)
    {
        var evidenceBytes = System.Text.Encoding.UTF8.GetBytes(
            $"{reading.ShipmentId}:{breachType}:{start:O}:{end:O}");
        var evidenceHash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(evidenceBytes)).ToLowerInvariant();

        return new BreachEvent
        {
            BreachId = Guid.NewGuid(),
            ShipmentId = config.ShipmentId,
            LegId = reading.LegId,
            BreachType = breachType,
            StartedAt = start,
            EndedAt = end,
            MaxDeviation = maxDeviation,
            EvidenceHash = evidenceHash,
            ConfidenceScore = confidence,
        };
    }
}
