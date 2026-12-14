namespace FrostLedger.Common.Mkt;

/// <summary>
/// Mean Kinetic Temperature (MKT) calculator.
///
/// MKT is defined in USP &lt;1079&gt; and ICH Q1A as the single equivalent
/// temperature at which the total amount of degradation over a period
/// equals the sum of degradations incurred at the varying temperatures
/// during that same period. It is calculated using the Arrhenius equation.
///
/// Formula:
///   MKT = ΔH/R  /  -ln( Σ(exp(-ΔH/R·Tᵢ)·Δtᵢ) / Σ(Δtᵢ) )
///
/// where:
///   ΔH  = activation energy in J/mol (default 83,140 J/mol = 83.14 kJ/mol)
///   R   = universal gas constant = 8.314 J/(mol·K)
///   Tᵢ  = temperature of interval i in Kelvin
///   Δtᵢ = duration of interval i in any consistent unit
/// </summary>
public static class MeanKineticTemperature
{
    private const double R = 8.314; // J/(mol·K)
    private const double KelvinOffset = 273.15;

    /// <summary>
    /// Calculate MKT from a sequence of (temperature_celsius, duration_seconds) pairs.
    /// </summary>
    /// <param name="intervals">Sequence of temperature readings and their durations.</param>
    /// <param name="activationEnergyKJ">
    /// Activation energy in kJ/mol. Default 83.14 kJ/mol per USP guidelines.
    /// For cold-chain biologics a value of 95–100 kJ/mol is often used.
    /// </param>
    /// <returns>MKT in degrees Celsius.</returns>
    public static double Calculate(
        IEnumerable<(double TempCelsius, double DurationSeconds)> intervals,
        double activationEnergyKJ = 83.14)
    {
        var deltaH = activationEnergyKJ * 1000; // convert to J/mol
        var list = intervals.ToList();

        if (list.Count == 0)
            throw new ArgumentException("At least one interval is required.");

        double sumExp = 0;
        double totalDuration = 0;

        foreach (var (temp, duration) in list)
        {
            if (duration < 0)
                throw new ArgumentException("Duration cannot be negative.");

            var tempK = temp + KelvinOffset;
            sumExp += Math.Exp(-deltaH / (R * tempK)) * duration;
            totalDuration += duration;
        }

        if (totalDuration == 0)
            throw new ArgumentException("Total duration must be greater than zero.");

        var mktKelvin = (deltaH / R) / -Math.Log(sumExp / totalDuration);
        return mktKelvin - KelvinOffset;
    }

    /// <summary>
    /// Calculate MKT directly from a list of <see cref="SensorReading"/> records,
    /// assuming uniform intervals (readings are evenly spaced).
    /// </summary>
    public static double CalculateFromReadings(
        IReadOnlyList<Common.Models.SensorReading> readings,
        double activationEnergyKJ = 83.14)
    {
        if (readings.Count < 2)
            throw new ArgumentException("At least two readings are required to infer intervals.");

        // Sort by timestamp
        var sorted = readings.OrderBy(r => r.Timestamp).ToList();

        var intervals = new List<(double, double)>(sorted.Count - 1);
        for (var i = 0; i < sorted.Count - 1; i++)
        {
            var midTemp = (sorted[i].TemperatureCelsius + sorted[i + 1].TemperatureCelsius) / 2.0;
            var duration = (sorted[i + 1].Timestamp - sorted[i].Timestamp).TotalSeconds;
            intervals.Add((midTemp, duration));
        }

        return Calculate(intervals, activationEnergyKJ);
    }
}
