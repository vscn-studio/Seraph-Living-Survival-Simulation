namespace Seraph.Core.Framework;

public readonly record struct BathHeatSource(double TemperatureC, double ConductanceWPerK);

/// <summary>Water and 45 kg copper shell, driven by source temperature and heat-transfer conductance.</summary>
public static class CopperBathHeating
{
    public static (WaterBatch Water, double RateCPerHour) Advance(WaterBatch water, double ambientC,
        IReadOnlyList<BathHeatSource> sources, double gameSeconds, double coolingHalfLife = 5400, double thermalKill = .00002)
    {
        if (water.Validate() is not null || !double.IsFinite(gameSeconds) || gameSeconds < 0
            || !double.IsFinite(ambientC) || !double.IsFinite(coolingHalfLife) || coolingHalfLife <= 0
            || sources.Any(s => !double.IsFinite(s.TemperatureC) || !double.IsFinite(s.ConductanceWPerK) || s.ConductanceWPerK < 0))
            throw new ArgumentException("Invalid copper bath thermal inputs.");
        if (water.VolumeL <= 0) return (water, 0);
        var capacity = water.VolumeL * 4184 + 45 * 385; // J/K: water specific heat plus copper shell.
        var loss = capacity * Math.Log(2) / coolingHalfLife;
        var conductance = loss + sources.Sum(s => s.ConductanceWPerK);
        var equilibrium = (ambientC * loss + sources.Sum(s => s.TemperatureC * s.ConductanceWPerK)) / conductance;
        var halfLife = capacity * Math.Log(2) / conductance;
        // The same exponential boundary drives heating, cooling and temperature-dependent disinfection.
        // Boiling caps stored sensible heat; the bath reservoir does not model evaporation.
        var next = BathWaterTreatment.AdvanceBoundary(water, equilibrium, gameSeconds, halfLife, thermalKill);
        var temperature = equilibrium + (water.TemperatureC - equilibrium) * Math.Exp(-conductance * gameSeconds / capacity);
        next = WaterHeating.AtTemperature(next, Math.Min(100, temperature));
        var rate = (equilibrium - next.TemperatureC) * conductance / capacity * 3600;
        if (next.TemperatureC >= 100 && rate > 0) rate = 0;
        return (next, rate);
    }
}
