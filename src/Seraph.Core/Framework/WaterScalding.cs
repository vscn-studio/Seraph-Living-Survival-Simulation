using Seraph.Core.State;

namespace Seraph.Core.Framework;

/// <summary>Real-time skin contact. Cooling removes retained heat, never the established wound.</summary>
public static class WaterScalding
{
    public static bool CoolingWater(double temperatureC) => temperatureC is >= -5 and <= 26;
    private static readonly (string Region, double Height)[] Regions =
        [("head-neck", .9), ("torso", .45), ("left-arm", .5), ("right-arm", .5), ("left-leg", 0), ("right-leg", 0)];

    public static FrameworkState Advance(FrameworkKernel kernel, FrameworkState state, double now,
        double? waterC, double immersion, double seconds, bool washing = false)
    {
        if (!BodyProfile.In(seconds, 0, 8) || !BodyProfile.In(immersion, 0, 1)
            || waterC is { } temperature && !DrinkingTemperature.IsDrinkable(temperature)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (seconds == 0) return state;
        foreach (var (region, height) in Regions)
        {
            var contact = waterC is not null && (washing || immersion > height);
            var heat = contact ? Math.Clamp((waterC!.Value - 60) / 40, 0, 1) : 0;
            var cool = contact && CoolingWater(waterC!.Value);
            var wound = state.Wounds.LastOrDefault(w => w.WaterScald && w.Region == region && (w.Healing < 1 || w.ResidualHeat > 0));
            var retained = Math.Max(wound?.ResidualHeat ?? 0, heat);
            // Cooling blocks afterburn immediately; ten seconds clears even full retained heat.
            var afterHeat = heat > 0 ? retained : Math.Max(0, retained - seconds / (cool ? 10 : 120));
            var afterburn = heat > 0 || cool ? 0 : Math.Min(seconds, retained * 120) * (retained + afterHeat) * .001;
            var damage = state.Downed.Active ? 0 : seconds * heat * heat * .07 + afterburn;
            if (wound is null && damage > 1e-8)
            {
                var injury = kernel.RecordInjury(state, new($"water-scald:{state.EventSequence + 1}:{region}", WoundKind.Burn,
                    region, Math.Clamp(damage / 20, .001, 1), InjuryEvidence.GameplayDistribution, now,
                    IntegrityDamage: damage, TissueDamage: Math.Clamp(damage / 20, 0, 1), PainIntensity: Math.Max(.1, heat)));
                if (!injury.Accepted) continue;
                state = injury.State;
                wound = state.Wounds[^1] with { WaterScald = true, ResidualHeat = afterHeat };
            }
            else if (wound is not null)
            {
                var outstanding = (wound.IntegrityDamage ?? 0) * (1 - wound.Healing);
                wound = wound with { ResidualHeat = afterHeat,
                    IntegrityDamage = damage > 0 ? Math.Min(1000001, outstanding + damage) : wound.IntegrityDamage,
                    TissueDamage = damage > 0 ? Math.Clamp((outstanding + damage) / 20, 0, 1) : wound.TissueDamage,
                    Healing = damage > 0 ? 0 : wound.Healing };
            }
            if (wound is null) continue;
            state = state with { Wounds = state.Wounds.Select(w => w.EventSequence == wound.EventSequence ? wound : w).ToArray(),
                Vitals = damage > 0 ? state.Vitals.Change(-damage, Anatomy.VitalIndex(region)) : state.Vitals };
        }
        return state;
    }
}
