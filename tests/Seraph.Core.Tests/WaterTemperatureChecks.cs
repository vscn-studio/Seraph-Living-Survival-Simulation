using System.Text.Json;
using Seraph.Core.Framework;
using Seraph.Core.State;

internal static class WaterTemperatureChecks
{
    internal static void Run()
    {
        void Check(bool yes, string why) { if (!yes) throw new Exception(why); }
        void Near(double a, double b) => Check(Math.Abs(a - b) < 1e-8, $"{a} != {b}");
        Near(DrinkingTemperature.ColdInjuryChance(-20, -5, .25, false), .04);
        Near(DrinkingTemperature.ColdInjuryChance(-20, -5, .25, true), .01);
        Near(DrinkingTemperature.ColdInjuryChance(-20, -30, .25, false), 0);
        var original = FrameworkState.Create("thermal-water");
        foreach (var temperature in new[] { -5d, 20, 50, 60 })
            Check(ReferenceEquals(original, DrinkingTemperature.Drink(original, temperature, -5, .25, 0)), "Ordinary water created stomach injury.");
        var coldHits = 0;
        for (int i = 0; i < 2000; i++)
        {
            var before = FrameworkState.Create("cold-drink-" + i);
            var cold = DrinkingTemperature.Drink(before, -20, -5, .25, 0);
            if (!cold.Complaints.Any(c => c.Id == "cold-stomach")) continue;
            coldHits++;
            Check(cold.Vitals.Integrity.SequenceEqual(before.Vitals.Integrity) && cold.Wounds.Length == 0
                && Treatments.Pain(cold) > 0, "Cold drinking should only injure the stomach and cause pain.");
        }
        Check(coldHits is > 30 and < 130, "Cold water risk is not low and probabilistic.");
        var hot = DrinkingTemperature.Drink(original, 80, -5, .25, 0);
        Check(hot.Vitals.Integrity.SequenceEqual(original.Vitals.Integrity) && hot.Wounds.Length == 0
            && DrinkingTemperature.StomachInjury(hot) > 0 && Treatments.Pain(hot) > 0
            && BodyFunctionResolver.Digestion(hot, BodyState.Create()) < 1, "Hot drinking did not injure the stomach or fabricated a skin wound.");
        var kernel = new FrameworkKernel();
        var scald = WaterScalding.Advance(kernel, original, 0, 80, .2, 8);
        var repeated = DrinkingTemperature.Drink(DrinkingTemperature.Drink(scald, 80, -5, .25, 0), 100, -5, .25, 5);
        Check(repeated.Vitals.Integrity.SequenceEqual(scald.Vitals.Integrity) && repeated.Wounds.SequenceEqual(scald.Wounds)
            && DrinkingTemperature.StomachInjury(repeated) > DrinkingTemperature.StomachInjury(hot),
            "Repeated hot drinks changed existing burns or failed to update the stomach injury.");
        Check(scald.Wounds.Length == 2 && scald.Wounds.All(w => w.Kind == WoundKind.Burn && w.Region.EndsWith("leg") && w.ResidualHeat > 0)
            && scald.Validate() is null, "Shallow hot water did not confine burns to the immersed legs.");
        var restored = JsonSerializer.Deserialize<FrameworkState>(JsonSerializer.Serialize(scald))!;
        Check(restored.Validate() is null && restored.Wounds.All(w => w.WaterScald && w.ResidualHeat > 0), "Saved burns lost residual heat.");
        foreach (var temperature in new[] { -5d, 10, 26 })
        {
            var cooled = WaterScalding.Advance(kernel, restored, 0, temperature, .2, 8);
            Check(cooled.Wounds.All(w => w.ResidualHeat == 0 && w.Healing == 0)
                && cooled.Vitals.Health == restored.Vitals.Health, "Cold treatment damaged or instantly healed the burn.");
        }
        foreach (var temperature in new double?[] { null, -5.1, 26.1 })
        {
            var untreated = WaterScalding.Advance(kernel, restored, 0, temperature, .2, 8);
            Check(untreated.Vitals.Health < restored.Vitals.Health && untreated.Wounds.Any(w => w.ResidualHeat > 0), "Invalid cooling water stopped afterburn.");
        }
        var whole = WaterScalding.Advance(kernel, restored, 0, null, 0, 8);
        var split = restored;
        for (int i = 0; i < 8; i++) split = WaterScalding.Advance(kernel, split, 0, null, 0, 1);
        Near(whole.Vitals.Health, split.Vitals.Health);
        Check(!WaterScalding.Advance(kernel, original, 0, 60, 1, 8).Wounds.Any(), "60 C boundary scalded.");
        var water = new WaterBatch { VolumeL = 300, TemperatureC = 20 };
        BathHeatSource[] fire = [new(700, 35)];
        var heated = CopperBathHeating.Advance(water, 20, fire, 1200);
        Check(heated.Water.TemperatureC is > 39 and < 42 && heated.RateCPerHour > 50, "Full copper bath did not warm in about twenty game minutes.");
        var partitioned = water;
        for (int i = 0; i < 40; i++) partitioned = CopperBathHeating.Advance(partitioned, 20, fire, 30).Water;
        Near(partitioned.TemperatureC, heated.Water.TemperatureC);
        Check(CopperBathHeating.Advance(water with { VolumeL = 40 }, 20, fire, 1200).Water.TemperatureC > heated.Water.TemperatureC,
            "Water mass did not slow heating.");
        Check(CopperBathHeating.Advance(water, 20, [new(300, 35)], 1200).Water.TemperatureC < heated.Water.TemperatureC,
            "Source temperature did not change heat transfer.");
        Near(CopperBathHeating.Advance(water, 20, fire, 0).Water.TemperatureC, 20);
        Check(CopperBathHeating.Advance(heated.Water, 20, [], 1200).RateCPerHour < 0, "Removed fire still heated the bath.");
        Console.WriteLine($"Thermal water: {coldHits}/2000 cold injuries; 300 L at 700 C source reaches {heated.Water.TemperatureC:F2} C in 20 game minutes.");
    }
}
