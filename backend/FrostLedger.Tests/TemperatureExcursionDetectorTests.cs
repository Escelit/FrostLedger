using FluentAssertions;
using FrostLedger.AnomalyDetector.Detectors;
using FrostLedger.Common.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FrostLedger.Tests;

public sealed class TemperatureExcursionDetectorTests
{
    private readonly TemperatureExcursionDetector _detector =
        new(NullLogger<TemperatureExcursionDetector>.Instance);

    private static ShipmentConfig Config(string shipmentId = "ship-1") => new()
    {
        ShipmentId = shipmentId,
        ProductHash = "hash",
        Manufacturer = "mfr",
        TempMinCelsius = 2.0,
        TempMaxCelsius = 8.0,
        HumidityMaxPercent = 75.0,
        ShockThresholdGForce = 3.0,
        MaxReadingGapSeconds = 600,
    };

    private static SensorReading Reading(
        string shipmentId,
        DateTimeOffset ts,
        double temp = 5.0,
        double humidity = 50.0,
        double? shock = null) => new()
    {
        ReadingId = Guid.NewGuid(),
        ShipmentId = shipmentId,
        LegId = "leg-1",
        DeviceId = "dev-1",
        Timestamp = ts,
        TemperatureCelsius = temp,
        HumidityPercent = humidity,
        ShockGForce = shock,
        DeviceSignatureBase64 = "sig",
    };

    [Fact]
    public void TemperatureExcursion_EmitsBreachWhenReturnedToRange()
    {
        var cfg = Config();
        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

        _detector.Analyse(Reading("ship-1", t0, temp: 5.0), cfg).Should().BeEmpty();
        _detector.Analyse(Reading("ship-1", t0.AddMinutes(5), temp: 10.5), cfg).Should().BeEmpty();
        _detector.Analyse(Reading("ship-1", t0.AddMinutes(10), temp: 12.0), cfg).Should().BeEmpty();

        var events = _detector.Analyse(Reading("ship-1", t0.AddMinutes(15), temp: 5.5), cfg);

        events.Should().ContainSingle(e => e.BreachType == BreachType.TemperatureExcursion);
        var breach = events.Single(e => e.BreachType == BreachType.TemperatureExcursion);
        breach.MaxDeviation.Should().BeApproximately(4.0, 0.001);
        breach.StartedAt.Should().Be(t0.AddMinutes(5));
        breach.EndedAt.Should().Be(t0.AddMinutes(15));
    }

    [Fact]
    public void HumidityExcursion_EmitsBreachWhenReturnedToRange()
    {
        var cfg = Config();
        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

        _detector.Analyse(Reading("ship-hum", t0, humidity: 82.0), cfg).Should().BeEmpty();
        var events = _detector.Analyse(Reading("ship-hum", t0.AddMinutes(5), humidity: 60.0), cfg);

        events.Should().ContainSingle(e => e.BreachType == BreachType.HumidityExcursion);
        events.Single(e => e.BreachType == BreachType.HumidityExcursion)
            .MaxDeviation.Should().BeApproximately(7.0, 0.001);
    }

    [Fact]
    public void ShockEvent_EmitsImmediatelyWhenThresholdExceeded()
    {
        var cfg = Config();
        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

        var events = _detector.Analyse(Reading("ship-shock", t0, shock: 4.5), cfg);

        events.Should().ContainSingle(e => e.BreachType == BreachType.ShockEvent);
        events.Single(e => e.BreachType == BreachType.ShockEvent)
            .MaxDeviation.Should().BeApproximately(1.5, 0.001);
    }

    [Fact]
    public void SensorFlatline_DetectedAfterFiveIdenticalReadings()
    {
        var cfg = Config();
        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

        for (var i = 0; i < 4; i++)
        {
            _detector.Analyse(Reading("ship-flat", t0.AddMinutes(i * 5), temp: 4.123, humidity: 55.0), cfg)
                .Should().BeEmpty();
        }

        var events = _detector.Analyse(Reading("ship-flat", t0.AddMinutes(20), temp: 4.123, humidity: 55.0), cfg);
        events.Should().ContainSingle(e => e.BreachType == BreachType.SensorTamper);
    }

    [Fact]
    public void CustodyGap_DetectedWhenGapExceedsThreshold()
    {
        var cfg = Config();
        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

        _detector.Analyse(Reading("ship-gap", t0), cfg).Should().BeEmpty();
        var events = _detector.Analyse(Reading("ship-gap", t0.AddMinutes(15)), cfg);

        events.Should().ContainSingle(e => e.BreachType == BreachType.CustodyGap);
    }

    [Fact]
    public void MultiShipmentIsolation_InterleavedShipmentsDoNotCorruptEachOther()
    {
        var cfgA = Config("ship-A");
        var cfgB = Config("ship-B");
        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

        // Start excursion on A, normal reading on B (2 hours later should not trigger gap on A!)
        _detector.Analyse(Reading("ship-A", t0, temp: 11.0), cfgA).Should().BeEmpty();
        _detector.Analyse(Reading("ship-B", t0.AddHours(2), temp: 5.0), cfgB).Should().BeEmpty();

        // End excursion on A 5 minutes after A's first reading
        var eventsA = _detector.Analyse(Reading("ship-A", t0.AddMinutes(5), temp: 5.0), cfgA);
        eventsA.Should().ContainSingle(e => e.BreachType == BreachType.TemperatureExcursion);
        eventsA.Should().NotContain(e => e.BreachType == BreachType.CustodyGap);
    }
}
