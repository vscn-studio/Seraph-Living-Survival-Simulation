namespace Seraph.Core.Framework;

public static class MicroclimateTemperatureModel
{
    public static double UndergroundAir(double annualC, double outdoorC, double depthBlocks, double roomHeatC = 0)
    {
        if (!double.IsFinite(annualC) || !double.IsFinite(outdoorC) || !double.IsFinite(depthBlocks)) return double.NaN;
        var seasonalRetention = Math.Exp(-Math.Max(0, depthBlocks) / 2.5);
        // Soil buffers the outside climate. A stove heats the air inside that boundary.
        return annualC + (outdoorC - annualC) * seasonalRetention + roomHeatC;
    }

    public static double Radiant(double airC, double annualC, double solarVisibility,
        bool footwear, double localHeatC = 0)
    {
        if (!double.IsFinite(airC) || !double.IsFinite(annualC)
            || !double.IsFinite(solarVisibility) || !double.IsFinite(localHeatC)) return double.NaN;
        var shade = 1 - Math.Clamp(solarVisibility, 0, 1);
        var groundBuffer = Math.Clamp(shade * .35 + (footwear ? .12 : 0), 0, .55);
        return airC + (annualC - airC) * groundBuffer + localHeatC;
    }
}
