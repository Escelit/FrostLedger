using FluentAssertions;
using FrostLedger.AuditService.Reports;
using FrostLedger.Common.Models;
using Xunit;

namespace FrostLedger.Tests;

public sealed class AuditReportGeneratorTests
{
    private readonly AuditReportGenerator _generator = new();

    private static AuditReportInput CreateInput(IReadOnlyList<BreachSummary>? breaches = null)
    {
        var t0 = new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
        return new AuditReportInput
        {
            ReportId = "rep-001",
            GeneratedBy = "regulator-service",
            ShipmentCreatedAt = t0,
            ShipmentStatus = breaches is { Count: > 0 } ? "Breached" : "Delivered",
            Config = new ShipmentConfig
            {
                ShipmentId = "ship-900",
                ProductHash = "prod-abc",
                Manufacturer = "G-MFR",
                TempMinCelsius = 2.0,
                TempMaxCelsius = 8.0,
                HumidityMaxPercent = 75.0,
            },
            Readings =
            [
                new SensorReading
                {
                    ReadingId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                    ShipmentId = "ship-900",
                    LegId = "leg-1",
                    DeviceId = "dev-1",
                    Timestamp = t0,
                    TemperatureCelsius = 4.0,
                    HumidityPercent = 50.0,
                    DeviceSignatureBase64 = "sig1",
                },
                new SensorReading
                {
                    ReadingId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                    ShipmentId = "ship-900",
                    LegId = "leg-1",
                    DeviceId = "dev-1",
                    Timestamp = t0.AddMinutes(30),
                    TemperatureCelsius = 6.0,
                    HumidityPercent = 52.0,
                    DeviceSignatureBase64 = "sig2",
                },
            ],
            CustodyLegs =
            [
                new CustodyLeg
                {
                    HandoffId = "leg-1",
                    From = "G-MFR",
                    To = "G-3PL",
                    ConditionRoot = "abcd",
                    InitiatedAt = t0,
                    AcceptedAt = t0.AddMinutes(35),
                    Status = "Accepted",
                },
            ],
            Breaches = breaches ?? [],
            BatchProofs =
            [
                new BatchProofEntry
                {
                    BatchId = "batch-1",
                    LegId = "leg-1",
                    MerkleRoot = "abcd",
                    ReadingCount = 2,
                    PeriodStart = t0,
                    PeriodEnd = t0.AddMinutes(30),
                    AnomalyFlagged = breaches is { Count: > 0 },
                },
            ],
        };
    }

    [Fact]
    public void Generate_ComputesStatsMktAndVerifiableHash()
    {
        var fixedNow = new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero);
        var report = _generator.Generate(CreateInput(), fixedNow);

        report.IsIntact.Should().BeTrue();
        report.OverallMinTempCelsius.Should().Be(4.0);
        report.OverallMaxTempCelsius.Should().Be(6.0);
        report.MeanKineticTemperatureCelsius.Should().BeApproximately(5.0, 0.05);
        report.TotalReadingCount.Should().Be(2);
        report.TotalBatchCount.Should().Be(1);
        report.ReportHash.Should().NotBeNullOrWhiteSpace();
        AuditReportGenerator.VerifyReportHash(report).Should().BeTrue();
    }

    [Fact]
    public void VerifyReportHash_DetectsTampering()
    {
        var fixedNow = new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero);
        var report = _generator.Generate(CreateInput(), fixedNow);
        var tampered = report with { OverallMaxTempCelsius = 2.0 };

        AuditReportGenerator.VerifyReportHash(tampered).Should().BeFalse();
    }

    [Fact]
    public void Generate_WithBreaches_MarksNotIntact()
    {
        var breach = new BreachSummary
        {
            BreachId = "b-1",
            BreachType = "TemperatureExcursion",
            OccurredAt = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero),
            DurationSeconds = 900,
            MaxDeviationCelsius = 3.5,
            Status = "Confirmed",
            EvidenceHash = "ev-1",
        };

        var report = _generator.Generate(CreateInput([breach]));
        report.IsIntact.Should().BeFalse();
        report.Breaches.Should().HaveCount(1);
    }
}
