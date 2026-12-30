using Seraph.Core.Simulation;
using Vintagestory.GameContent;
using Seraph.Core.State;
using Seraph.Core.Framework;
using Vintagestory.API.Common;

namespace Seraph.World;

internal enum SleepAdmission { Vanilla, Ready, Water = 4, Waiting, Storm, NoGround }

[Flags]
internal enum SleepFactors
{
    None = 0, Cold = 1, Hot = 2, Light = 4, Sun = 8, Damp = 16, Air = 32, Pollution = 64,
    Pain = 128, Dermatitis = 256, Treatment = 512, Airflow = 1024, Evaporation = 2048, Bath = 4096,
    Ice = 8192, Humid = 16384, Rain = 32768, Immersed = 65536, WarmBedding = 131072, CoolBedding = 262144
}

internal readonly record struct SleepConditions(double Efficiency, double Support, SleepFactors Factors, SleepAdmission Status)
{
    internal double FeelsLikeC { get; init; }
    internal double AirExchange { get; init; }
    internal double EnvironmentBase { get; init; }
    internal double BodyFactor { get; init; }

    internal SleepConditions WithBedding(SleepSurface bed)
    {
        if (bed.InsulationClo <= 0 || EnvironmentBase <= 0 || Factors.HasFlag(SleepFactors.Immersed)) return this;
        var dry = Factors.HasFlag(SleepFactors.Rain) ? .35 : 1;
        var warmth = bed.InsulationClo * dry * 5;
        // Air movement can relieve heat discomfort, never chill a comfortable sleeper.
        var relief = Math.Min(Math.Max(0, FeelsLikeC + warmth - 28), 4 * bed.Breathability * AirExchange * dry);
        var adjusted = FeelsLikeC + warmth - relief;
        var flags = Factors & ~(SleepFactors.Hot | SleepFactors.Cold);
        if (adjusted < 16) flags |= SleepFactors.Cold;
        if (adjusted > 28) flags |= SleepFactors.Hot;
        if (FeelsLikeC < 16 && adjusted > FeelsLikeC) flags |= SleepFactors.WarmBedding;
        if (FeelsLikeC > 28 && adjusted < FeelsLikeC) flags |= SleepFactors.CoolBedding;
        return this with {
            FeelsLikeC = adjusted, Factors = flags,
            Efficiency = BedRestProperties.ThermalComfort(adjusted, EnvironmentBase) * BodyFactor
        };
    }

    internal double Quality(double surface) => Efficiency <= 0 || surface <= 0 ? 0
        : BedRestProperties.SleepEfficiency(surface * Efficiency + Support);
}

internal static class BedRestProperties
{
    internal const string AdmissionAttribute = "vsslssmod-sleep-admission";
    internal const double MinimumSleepEfficiency = .30;

    internal static double SleepEfficiency(double quality) =>
        Math.Clamp(quality, MinimumSleepEfficiency, 1);

    internal static double ThermalComfort(double feelsLike, double environment)
    {
        var outside = Math.Max(0, Math.Max(16 - feelsLike, feelsLike - 28));
        return SleepEfficiency(environment * Math.Max(.5, 1 - outside * .025));
    }

    // Only the sleeping interval sees the bedding. Never edit the weather sample,
    // the worn equipment or the head exposure of someone under a blanket.
    internal static EnvironmentSample SleepBoundary(EnvironmentSample sample, SleepSurface bed, bool immersed, bool raining)
    {
        if (bed.InsulationClo <= 0 || immersed || sample.WaterImmersionFraction > 0) return sample;
        var dry = raining || sample.RainFilmInflowKgPerSecond > 0 ? .35 : 1;
        var insulation = dry * bed.InsulationClo;
        var regions = sample.ColdExposureByRegion;
        if (bed.BlanketCoverage > 0 && regions.Count > 0 && sample.AirTemperatureC < 0)
            regions = regions.ToDictionary(p => p.Key, p => p.Key == "head-neck" ? p.Value : p.Value * (1 - dry * bed.BlanketCoverage));
        return sample with {
            ClothingInsulationClo = Math.Min(20, sample.ClothingInsulationClo + insulation),
            ClothingEvaporativeResistanceM2PaPerW = Math.Min(10000,
                sample.ClothingEvaporativeResistanceM2PaPerW + 20 * insulation * (1 - bed.Breathability)),
            ColdExposureByRegion = regions
        };
    }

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
    internal static SleepConditions Evaluate(EnvironmentSample? e, int light, bool immersed, bool raining,
        double pain, double dermatitis, double support, bool sleeping = false, double bathCooling = 0, double filmKg = 0)
    {
        immersed |= e?.WaterImmersionFraction > 0;
        raining |= e?.RainFilmInflowKgPerSecond > 0;
        if (!sleeping && immersed) return new(0, 0, 0, SleepAdmission.Water);
        if (e is not { IsValid: true }) return new(0, 0, 0, SleepAdmission.Waiting);
        var airflow = Math.Min(6, 2 * Math.Sqrt(e.WindSpeedMps));
        var humidity = Math.Max(0, e.AirTemperatureC - 28) * Math.Max(0, e.RelativeHumidity - .5);
        var feelsLike = .7 * e.AirTemperatureC + .3 * e.RadiantTemperatureC
            + Math.Clamp((e.ClothingInsulationClo - .6) * 5, -3, 12)
            - airflow + Math.Min(8, e.AbsorbedSolarPowerW / 15) + humidity;
        // This is comfort only. The thermal kernel pays for evaporation from the actual skin water film.
        var wet = e.DampSkin || immersed || raining;
        var moisture = Math.Min(1, Math.Max(wet ? .65 : 0, filmKg / .06));
        var evaporation = immersed ? 0 : moisture * (1 - e.RelativeHumidity) * (1 + Math.Min(2, airflow));
        var afterBath = Math.Min(bathCooling, Math.Max(0, feelsLike - 28));
        var evaporativeRelief = Math.Min(evaporation, Math.Max(0, feelsLike - afterBath - 28));
        var hot = feelsLike > 28;
        feelsLike -= afterBath + evaporativeRelief;
        var brightness = Math.Max(Math.Clamp((light - 8) / 23d, 0, 1), Math.Min(1, e.AbsorbedSolarPowerW / 80));
        var factors = feelsLike < 16 ? SleepFactors.Cold : feelsLike > 28 ? SleepFactors.Hot : SleepFactors.None;
        if (brightness > .05) factors |= e.AbsorbedSolarPowerW > 8 ? SleepFactors.Sun : SleepFactors.Light;
        if (immersed) factors |= SleepFactors.Immersed;
        else if (raining) factors |= SleepFactors.Rain;
        else if (wet && (!hot || e.RelativeHumidity >= .65)) factors |= SleepFactors.Damp;
        if (humidity > .1) factors |= SleepFactors.Humid;
        if (feelsLike + airflow > 28 && airflow > .1) factors |= SleepFactors.Airflow;
        if (afterBath > 0) factors |= SleepFactors.Bath;
        if (evaporativeRelief > .05) factors |= SleepFactors.Evaporation;
        if (e.IceCoolingC > 0) factors |= SleepFactors.Ice;
        if (e.RoomVentilation < .9) factors |= SleepFactors.Air;
        if (e.AirPollution > .05) factors |= SleepFactors.Pollution;
        if (pain > .01) factors |= SleepFactors.Pain;
        if (dermatitis > .01) factors |= SleepFactors.Dermatitis;
        if (support > 0) factors |= SleepFactors.Treatment;
        var dampness = immersed ? .65 : raining ? .8 : (factors & SleepFactors.Damp) != 0 ? .92 : 1;
        var environment = (1 - .25 * brightness) * dampness
            * (.9 + e.RoomVentilation * .1) * (1 - e.AirPollution * .3);
        var body = (1 - .2 * pain) * (1 - .2 * dermatitis);
        return new(ThermalComfort(feelsLike, environment) * body, support, factors, SleepAdmission.Ready) {
            FeelsLikeC = feelsLike, BodyFactor = body, EnvironmentBase = environment,
            AirExchange = (.5 + .5 * e.RoomVentilation) * (1 - .75 * e.RelativeHumidity)
        };
    }

    internal static string Reason(SleepAdmission status) => status switch {
        SleepAdmission.Water => "sleep-water", SleepAdmission.Storm => "sleep-storm",
        SleepAdmission.NoGround => "sleep-no-ground", _ => "bed-rest-waiting"
    };

    private static readonly (SleepFactors Factor, string Key)[] Labels = [
        (SleepFactors.Cold, "cold"), (SleepFactors.Hot, "hot"), (SleepFactors.Light, "light"),
        (SleepFactors.Sun, "sun"), (SleepFactors.Damp, "damp"), (SleepFactors.Air, "air"),
        (SleepFactors.Pollution, "pollution"), (SleepFactors.Pain, "pain"),
        (SleepFactors.Dermatitis, "dermatitis"), (SleepFactors.Treatment, "treatment"),
        (SleepFactors.Airflow, "airflow"), (SleepFactors.Evaporation, "evaporation"), (SleepFactors.Bath, "bath"),
        (SleepFactors.Ice, "ice"), (SleepFactors.Humid, "humid"), (SleepFactors.Rain, "exposed"),
        (SleepFactors.Immersed, "immersed"), (SleepFactors.WarmBedding, "bedding-warm"), (SleepFactors.CoolBedding, "bedding-cool")
    ];

    internal static string Details(double surface, SleepFactors factors, double quality, bool clinical, string? language = null)
    {
        string Text(string key, params object[] args) => LocalizedText.GetL(language, "vsslssmod:sleep-" + key, args);
        var parts = new List<string> { Text("surface", 100 * surface) };
        foreach (var (factor, key) in Labels)
            if ((factors & factor) != 0) parts.Add(Text(key));
        if ((factors & ~(SleepFactors.Treatment | SleepFactors.Bath | SleepFactors.Ice | SleepFactors.Airflow | SleepFactors.Evaporation
            | SleepFactors.WarmBedding | SleepFactors.CoolBedding)) == 0) parts.Add(Text("comfortable"));
        var bonus = SleepBenefits.FromQuality(quality);
        if (clinical && bonus.DiseaseRecovery > 0)
            parts.Add(Text("benefits", bonus.DiseaseRecovery * 100, bonus.Filtration * 100));
        return string.Join(" · ", parts);
    }

    internal static SleepSurface Surface(Block? bed, BlockEntityBed? seat = null, ItemStack? held = null)
    {
        if (ModularBedComfort.IsModular(bed) && ModularBedComfort.Resolve(bed!, seat, held) is { } surface) return surface;
        return new(NativeQuality(bed));
    }

    internal static double Quality(Block? bed) => Surface(bed).Quality;

    private static double NativeQuality(Block? bed)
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
