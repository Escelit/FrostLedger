using System.Collections.Concurrent;
using FrostLedger.Common.Models;
using Microsoft.Extensions.Logging;

namespace FrostLedger.AnomalyDetector.Detectors;

/// <summary>
/// Detects temperature excursions, humidity excursions, shock events,
/// sensor flatlines, and custody gaps in streams of sensor readings.
///
/// State is isolated per shipment ID and thread-safe, so a single detector
/// instance can safely process concurrent streams for multiple shipments.
/// </summary>
public sealed class TemperatureExcursionDetector
{
    private readonly ILogger<TemperatureExcursionDetector> _logger;
    private readonly ConcurrentDictionary<string, ShipmentState> _states = new();

    public const int TrendWindowSize = 10;
    public const int FlatlineWindowSize = 5;
    public const int PredictiveLeadSeconds = 300; // 5 minutes

    public TemperatureExcursionDetector(ILogger<TemperatureExcursionDetector> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Analyse a single reading against the shipment config.
    /// Returns zero or more breach events.
    /// </summary>
    public IReadOnlyList<BreachEvent> Analyse(
        SensorReading reading,
        ShipmentConfig config)
    {
        var state = _states.GetOrAdd(config.ShipmentId, _ => new ShipmentState());
        lock (state.SyncRoot)
        {
            return AnalyseCore(state, reading, config);
        }
    }

    private IReadOnlyList<BreachEvent> AnalyseCore(
        ShipmentState state,
        SensorReading reading,
        ShipmentConfig config)
    {
        var events = new List<BreachEvent>();

        // Maintain sliding window
        state.Window.Enqueue(reading);
        if (state.Window.Count > TrendWindowSize)
            state.Window.Dequeue();

        // 1. Gap detection
        var prev = state.Window.Count >= 2
            ? state.Window.Reverse().Skip(1).First()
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
        if (state.Window.Count >= FlatlineWindowSize)
        {
            var recent = state.Window.TakeLast(FlatlineWindowSize).ToList();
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
            if (state.TempExcursionStart is null)
            {
                state.TempExcursionStart = reading;
                state.TempPeakDeviation = deviation;
                _logger.LogWarning(
                    "Temperature excursion started on shipment {ShipmentId}: {Temp:F2}°C (allowed {Min}–{Max}°C)",
                    config.ShipmentId, reading.TemperatureCelsius,
                    config.TempMinCelsius, config.TempMaxCelsius);
            }
            else
            {
                state.TempPeakDeviation = Math.Max(state.TempPeakDeviation, deviation);
            }
        }
        else if (state.TempExcursionStart is not null)
        {
            // Excursion ended
            var duration = reading.Timestamp - state.TempExcursionStart.Timestamp;
            _logger.LogInformation(
                "Temperature excursion ended on shipment {ShipmentId}: duration {Duration}, peak deviation {Dev:F2}°C",
                config.ShipmentId, duration, state.TempPeakDeviation);

            events.Add(CreateBreachEvent(
                reading, config,
                BreachType.TemperatureExcursion,
                state.TempExcursionStart.Timestamp, reading.Timestamp,
                state.TempPeakDeviation,
                CalculateConfidence(duration, state.TempPeakDeviation)));

            state.TempExcursionStart = null;
            state.TempPeakDeviation = 0;
        }

        // 4. Humidity excursion
        var humidityDeviation = reading.HumidityPercent > config.HumidityMaxPercent
            ? reading.HumidityPercent - config.HumidityMaxPercent
            : 0;

        if (humidityDeviation > 0)
        {
            if (state.HumidityExcursionStart is null)
            {
                state.HumidityExcursionStart = reading;
                state.HumidityPeakDeviation = humidityDeviation;
                _logger.LogWarning(
                    "Humidity excursion started on shipment {ShipmentId}: {Hum:F1}% (max {Max}%)",
                    config.ShipmentId, reading.HumidityPercent, config.HumidityMaxPercent);
            }
            else
            {
                state.HumidityPeakDeviation = Math.Max(state.HumidityPeakDeviation, humidityDeviation);
            }
        }
        else if (state.HumidityExcursionStart is not null)
        {
            var duration = reading.Timestamp - state.HumidityExcursionStart.Timestamp;
            events.Add(CreateBreachEvent(
                reading, config,
                BreachType.HumidityExcursion,
                state.HumidityExcursionStart.Timestamp, reading.Timestamp,
                state.HumidityPeakDeviation,
                CalculateConfidence(duration, state.HumidityPeakDeviation)));

            state.HumidityExcursionStart = null;
            state.HumidityPeakDeviation = 0;
        }

        // 5. Shock event
        if (config.ShockThresholdGForce.HasValue &&
            reading.ShockGForce.HasValue &&
            reading.ShockGForce.Value > config.ShockThresholdGForce.Value)
        {
            var shockExcess = reading.ShockGForce.Value - config.ShockThresholdGForce.Value;
            _logger.LogWarning(
                "Shock event detected on shipment {ShipmentId}: {Shock:F2}g (max {Max:F2}g)",
                config.ShipmentId, reading.ShockGForce.Value, config.ShockThresholdGForce.Value);

            events.Add(CreateBreachEvent(
                reading, config,
                BreachType.ShockEvent,
                reading.Timestamp, reading.Timestamp,
                shockExcess,
                0.98));
        }

        // 6. Predictive warning (does not create a formal breach, only logs)
        if (state.Window.Count >= 3)
        {
            var projected = ProjectedTempInSeconds(state.Window.ToList(), PredictiveLeadSeconds);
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

    private sealed class ShipmentState
    {
        public object SyncRoot { get; } = new();
        public Queue<SensorReading> Window { get; } = new();
        public SensorReading? TempExcursionStart { get; set; }
        public double TempPeakDeviation { get; set; }
        public SensorReading? HumidityExcursionStart { get; set; }
        public double HumidityPeakDeviation { get; set; }
    }
}
