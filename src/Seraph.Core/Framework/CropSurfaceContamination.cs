namespace Seraph.Core.Framework;

public static class CropSurfaceContamination
{
    // Rinsing exchanges surface contamination with a small film of local water.
    // Uniform water approaches the same residual load regardless of tick frequency.
    public static IReadOnlyDictionary<string, double> Rinse(IReadOnlyDictionary<string, double> old,
        WaterBatch water, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || water.VolumeL <= 0 || water.Validate() is not null) return old;
        var suspended = water.Turbidity;
        var burden = water.EntericHazardPerL + water.PathogensPerL.Values.Sum();
        var rate = .65 * Math.Pow(1 - .9 * suspended, 2) / (1 + Math.Min(4, burden));
        var remaining = Math.Exp(-rate * seconds);
        // Model 5–25 mL equivalent contact per item. Mud carries more residue.
        var film = .005 + .020 * suspended;
        var source = PathogenLoads.WithGenericEnteric(water.PathogensPerL, water.EntericHazardPerL);
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in old.Keys.Union(source.Keys))
        {
            var value = old.GetValueOrDefault(key) * remaining + source.GetValueOrDefault(key) * film * (1 - remaining);
            if (value > PathogenLoads.StorageEpsilon) result[key] = value;
        }
        return result;
    }

    /// <summary>Constant cached source; exact 24-game-hour half-life, independent of callback partition.</summary>
    public static IReadOnlyDictionary<string, double> Advance(IReadOnlyDictionary<string, double> old,
        RegionalEnvironment region, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return old;
        var k = Math.Log(2) / 86400;
        var retained = Math.Exp(-k * seconds);
        var input = PathogenLoads.Add(region.SoilAgents, region.SurfaceAgents);
        var generic = region.SoilPathogens + region.SurfacePathogens;
        if (generic > 0) input = PathogenLoads.Add(input, new Dictionary<string, double> { ["water-enteric"] = generic });
        return PathogenLoads.Add(PathogenLoads.Scale(old, retained), PathogenLoads.Scale(input, (1 - retained) / k / 3600 * .02));
    }
}
