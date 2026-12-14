using Seraph.Core.State;
using Vintagestory.API.Common;

namespace Seraph.World;

internal static class BedRestProperties
{
    internal const string RequiredSurface = "vsslssmod-sleep-surface";
    internal const double MinimumSleepEfficiency = .30;

    internal static double SleepEfficiency(double quality) =>
        Math.Clamp(quality, MinimumSleepEfficiency, 1);

    internal static double Ground(Block block)
    {
        var code = block.Code?.Path ?? "";
        if (code.StartsWith("stonepath", StringComparison.Ordinal) || code.StartsWith("gravelpath", StringComparison.Ordinal))
            return .22;
        if (code.StartsWith("carpet-", StringComparison.Ordinal) || code.StartsWith("rug-", StringComparison.Ordinal))
            return .68;
        return block.BlockMaterial switch {
            EnumBlockMaterial.Cloth => .68,
            EnumBlockMaterial.Soil => .58,
            EnumBlockMaterial.Sand => .52,
            EnumBlockMaterial.Wood => .46,
            EnumBlockMaterial.Stone or EnumBlockMaterial.Ore or EnumBlockMaterial.Brick => .30,
            EnumBlockMaterial.Gravel => .22,
            EnumBlockMaterial.Ice or EnumBlockMaterial.Metal or EnumBlockMaterial.Snow => .18,
            EnumBlockMaterial.Water or EnumBlockMaterial.Lava or EnumBlockMaterial.Fire or EnumBlockMaterial.Air => 0,
            _ => .38
        };
    }

    // Combine radiant and air temperature with clothing, wind chill, humidity and direct solar gain.
    internal static double Environment(EnvironmentSample e, int light)
    {
        if (!e.IsValid || e.RainFilmInflowKgPerSecond > 0 || e.WaterImmersionFraction > 0) return 0;
        var feelsLike = .7 * e.AirTemperatureC + .3 * e.RadiantTemperatureC
            + Math.Clamp((e.ClothingInsulationClo - .6) * 5, -3, 12)
            - 2 * Math.Sqrt(e.WindSpeedMps) + Math.Min(8, e.AbsorbedSolarPowerW / 15)
            + Math.Max(0, e.AirTemperatureC - 24) * Math.Max(0, e.RelativeHumidity - .5);
        var temperature = Math.Clamp(1 - Math.Max(0, Math.Abs(feelsLike - 20) - 3) / 24, MinimumSleepEfficiency, 1);
        var brightness = Math.Max(Math.Clamp((light - 8) / 23d, 0, 1), Math.Min(1, e.AbsorbedSolarPowerW / 80));
        return SleepEfficiency(temperature * (1 - .5 * brightness) * (e.DampSkin ? .75 : 1)
            * (.82 + e.RoomVentilation * .18) * (1 - e.AirPollution * .3));
    }

    // Minimum surface comfort in percent. 101 blocks even the best bed, 0 delegates to vanilla.
    internal static int Minimum(double need, double environment)
    {
        if (environment <= 0) return 101;
        var quality = Math.Max(.18, (.90 - need) / .60);
        return (int)Math.Ceiling(Math.Min(101, 100 * quality / environment) - 1e-9);
    }

    internal static double Quality(Block? bed)
    {
        if (bed is null) return .45;
        var configured = bed.Attributes?["sleepEfficiency"].AsDouble(double.NaN) ?? double.NaN;
        if (double.IsFinite(configured)) return Math.Clamp(configured / .8, .45, 1);
        var path = bed.Code?.Path ?? "";
        if (path.Contains("comfy", StringComparison.OrdinalIgnoreCase)) return 1;
        if (path.Contains("hay", StringComparison.OrdinalIgnoreCase) || path.Contains("straw", StringComparison.OrdinalIgnoreCase)) return .68;
        if (path.Contains("mattress", StringComparison.OrdinalIgnoreCase)) return .9;
        if (path.Contains("bed", StringComparison.OrdinalIgnoreCase)) return .95;
        return .45;
    }
}
