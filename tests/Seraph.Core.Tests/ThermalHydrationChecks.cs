using Seraph.Core.Framework;
using Seraph.Core.Simulation;
using Seraph.Core.State;

internal static class ThermalHydrationChecks
{
    internal static void Run()
    {
        var profile = BodyProfile.Default;
        var options = new ModelOptions { EnableRespiration = false, EnableInsensibleWaterLoss = false,
            EnableFecalWaterLoss = false, EnableEvaporation = false, MaximumShiveringPowerW = 0 };
        var kernel = new SimulationKernel(profile, options);
        var state = BodyState.Create(profile);
        var plain = kernel.Advance(state, EnvironmentSample.Neutral with { AirTemperatureC = 45, RadiantTemperatureC = 45 }, new(), 8);
        var sunny = kernel.Advance(state, EnvironmentSample.Neutral with { AirTemperatureC = 45, RadiantTemperatureC = 45,
            AbsorbedSolarPowerW = 500 }, new(), 8);
        Check(plain.Accepted && sunny.Accepted && sunny.State.SkinTemperatureC > plain.State.SkinTemperatureC,
            "Solar load did not warm the skin boundary.");

        var heat = EnvironmentSample.Neutral with { AirTemperatureC = 50, RadiantTemperatureC = 50, ClothingInsulationClo = 0 };
        var stillGain = -kernel.DryHeatPowerW(37, heat);
        var breezeGain = -kernel.DryHeatPowerW(37, heat with { WindSpeedMps = .1 });
        Check(stillGain > 0 && breezeGain > stillGain && breezeGain < 1.1 * stillGain,
            "A light breeze in hot air should add a small amount of heat to bare skin.");

        // A single substep isolates the secretion limit before new sweat wets the skin.
        var hot = state with { CoreTemperatureC = 41, SkinTemperatureC = 37 };
        double PeakSweat(BodyState body, ModelOptions settings)
        {
            var step = new SimulationKernel(profile, settings).Advance(body, EnvironmentSample.Neutral, new(), .25);
            Check(step.Accepted && Math.Abs(step.Diagnostics.TotalWaterBalanceResidualL) < 1e-9,
                step.Error ?? "Peak sweating broke water conservation.");
            return step.Diagnostics.SweatWaterL * 3600 / .25;
        }
        var dry = PeakSweat(hot, options);
        var damp = PeakSweat(hot with { SkinFilmWaterKg = .05 }, options);
        var soaked = PeakSweat(hot with { SkinFilmWaterKg = .2 }, options);
        var depleted = PeakSweat(hot with { BodyWaterL = profile.ReferenceBodyWaterL - 8 }, options);
        Check(Math.Abs(dry - 1.2) < 1e-8 && dry > damp && damp > soaked && soaked > 0 && depleted < dry,
            "Peak sweating must respond to wet skin and depleted water reserves.");
        Check(Math.Abs(PeakSweat(hot, options with { MaximumSweatLPerSecond = .6 / 3600 }) - .6) < 1e-8
            && PeakSweat(hot, options with { EnableSweating = false }) == 0, "Explicit sweat limits were ignored.");

        var supported = NutritionState.Starting();
        var deficient = supported with { Reserve = (double[])supported.Reserve.Clone(), DeficiencyBurden = (double[])supported.DeficiencyBurden.Clone() };
        deficient.Reserve[Nutrients.IndexOf("electrolytes")] = 0;
        deficient.Reserve[Nutrients.IndexOf("carbohydrate")] = 0;
        deficient.DeficiencyBurden[Nutrients.IndexOf("protein")] = 1;
        deficient.DeficiencyBurden[Nutrients.IndexOf("fat")] = 1;
        var full = NutrientInteractions.WaterAbsorptionSupport(supported);
        var low = NutrientInteractions.WaterAbsorptionSupport(deficient);
        Check(full <= 1 && full >= .9 && low < full && low >= .7,
            "Nutrition water support was not bounded or directional.");
        Console.WriteLine($"PASS peak sweat in L/h: dry {dry:F2}, damp {damp:F2}, soaked {soaked:F2}, depleted {depleted:F2}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
