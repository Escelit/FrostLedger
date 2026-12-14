using FluentAssertions;
using FrostLedger.Common.Mkt;
using Xunit;

namespace FrostLedger.Tests;

public sealed class MktTests
{
    [Fact]
    public void ConstantTemperature_MktEqualsTemperature()
    {
        // If all readings are at exactly 5°C, MKT must equal 5°C
        var intervals = Enumerable.Range(0, 10)
            .Select(_ => (TempCelsius: 5.0, DurationSeconds: 300.0));

        var mkt = MeanKineticTemperature.Calculate(intervals);
        mkt.Should().BeApproximately(5.0, precision: 0.01);
    }

    [Fact]
    public void HigherTemperatureWeighsMore()
    {
        // 1 hour at 10°C, 1 hour at 20°C → MKT > arithmetic mean (15°C)
        var intervals = new[]
        {
            (TempCelsius: 10.0, DurationSeconds: 3600.0),
            (TempCelsius: 20.0, DurationSeconds: 3600.0),
        };

        var mkt = MeanKineticTemperature.Calculate(intervals);
        mkt.Should().BeGreaterThan(15.0);
        mkt.Should().BeLessThan(20.0);
    }

    [Fact]
    public void EmptyInput_Throws()
    {
        var act = () => MeanKineticTemperature.Calculate([]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void NegativeDuration_Throws()
    {
        var act = () => MeanKineticTemperature.Calculate([(5.0, -1.0)]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TypicalVaccineJourney_WithinReasonableBounds()
    {
        // Simulate a 48-hour vaccine shipment with a brief excursion
        var intervals = new List<(double, double)>
        {
            (4.0, 86400),  // 24h at 4°C (ideal)
            (10.0, 3600),  // 1h at 10°C (mild excursion)
            (5.0, 83600),  // rest of journey at 5°C
        };

        var mkt = MeanKineticTemperature.Calculate(intervals);
        // MKT should be between 4°C and 10°C, but closer to 4-5°C
        mkt.Should().BeGreaterThan(4.0);
        mkt.Should().BeLessThan(10.0);
    }
}
