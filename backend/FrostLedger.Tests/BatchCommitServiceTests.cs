using FluentAssertions;
using FrostLedger.Common.Models;
using FrostLedger.Ingestor.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace FrostLedger.Tests;

public sealed class BatchCommitServiceTests
{
    private static SensorReading MakeReading(string shipmentId, int offsetMinutes) => new()
    {
        ReadingId = Guid.NewGuid(),
        ShipmentId = shipmentId,
        LegId = "leg-1",
        DeviceId = "dev-1",
        Timestamp = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero).AddMinutes(offsetMinutes),
        TemperatureCelsius = 4.5,
        HumidityPercent = 55.0,
        DeviceSignatureBase64 = "sig",
    };

    [Fact]
    public async Task FlushAll_PropagatesAnomalyFlagFromBufferAndEvaluator()
    {
        var stellar = Substitute.For<IStellarClient>();
        var repo = Substitute.For<IReadingRepository>();
        var evaluator = Substitute.For<IBatchAnomalyEvaluator>();
        evaluator.HasAnomaliesAsync("ship-2", Arg.Any<IReadOnlyList<SensorReading>>(), Arg.Any<CancellationToken>())
            .Returns(true);
        evaluator.HasAnomaliesAsync("ship-1", Arg.Any<IReadOnlyList<SensorReading>>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var sut = new BatchCommitService(
            NullLogger<BatchCommitService>.Instance,
            stellar,
            repo,
            new BatchCommitOptions { WindowSeconds = 300 },
            evaluator);

        sut.Enqueue(MakeReading("ship-1", 0), anomalyFlagged: true);
        sut.Enqueue(MakeReading("ship-2", 0), anomalyFlagged: false);

        await sut.FlushAllAsync(CancellationToken.None);

        await stellar.Received(1).CommitBatchAsync(
            Arg.Is<BatchCommitRequest>(r => r.ShipmentId == "ship-1" && r.AnomalyFlagged),
            Arg.Any<CancellationToken>());
        await stellar.Received(1).CommitBatchAsync(
            Arg.Is<BatchCommitRequest>(r => r.ShipmentId == "ship-2" && r.AnomalyFlagged),
            Arg.Any<CancellationToken>());
    }
}
