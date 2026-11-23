namespace Seraph.Core.Framework;

/// <summary>Temperature response for water consumed by a player.</summary>
public static class DrinkingTemperature
{
    public const double MinimumC = -20;
    public const double MaximumC = 50;

    public static bool IsDrinkable(double temperatureC)
        => double.IsFinite(temperatureC) && temperatureC is >= -80 and <= 110;

    public static bool InNormalRange(double temperatureC)
        => double.IsFinite(temperatureC) && temperatureC is >= MinimumC and <= MaximumC;

    public static double ColdInjuryChance(double temperatureC, double coldResistanceC, double litres, bool hasFood)
        => Math.Clamp((coldResistanceC - temperatureC) / 15, 0, 3)
            * (hasFood ? .01 : .04) * Math.Clamp(litres / .25, 0, 4);

    public static FrameworkState Drink(FrameworkState state, double temperatureC, double coldResistanceC, double litres, double now)
    {
        if (!IsDrinkable(temperatureC) || !double.IsFinite(coldResistanceC) || !double.IsFinite(litres) || litres <= 0) return state;
        var hot = temperatureC > 60;
        var chance = ColdInjuryChance(temperatureC, coldResistanceC, litres, state.Nutrition.GutMassG - state.Nutrition.GutFoodWaterG > 1);
        if (!hot && chance <= 0) return state;
        var random = new DeterministicRandom(state.RandomState);
        if (!hot)
        {
            var injured = random.NextUnit() < chance;
            state = state with { RandomState = random.State };
            if (!injured) return state;
        }
        var severity = Math.Clamp((hot ? (temperatureC - 60) / 40 : (coldResistanceC - temperatureC) / 30) * litres / .25, .05, .8);
        if (!state.Downed.Active) state = state with { Vitals = state.Vitals.Change(-severity * (hot ? 3 : 1)) };
        var id = hot ? "hot-stomach" : "cold-stomach";
        return Treatments.Complain(state, id, "drinking-water", now, hot ? 12 * 3600 : 4 * 3600,
            Math.Max(severity, Treatments.ComplaintSeverity(state, id)));
    }

    public static double StomachInjury(FrameworkState state) => Math.Max(Treatments.ComplaintSeverity(state, "cold-stomach"),
        Treatments.ComplaintSeverity(state, "hot-stomach"));

    public static double AbsorptionMultiplier(double temperatureC)
        => IsDrinkable(temperatureC) ? 1 : 0;

    /// <summary>Short-lived thermal stimulus in degrees C, positive for heat.</summary>
    public static double ThermalStimulusC(double temperatureC) => 0;
}
