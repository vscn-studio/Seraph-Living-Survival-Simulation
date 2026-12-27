using Seraph.Core.State;

namespace Seraph.Core.Framework;

/// <summary>Bounded gameplay pacing, not a clinical sleep or dehydration model.</summary>
public static class RestFeedback
{
    public const double IntakeReliefSeconds = 150;
    public static double Stress(BodyState body, BodyProfile profile)
    {
        var dehydration = Hydration.Stage(body, profile) / 5d;
        // Available digestive energy counts; unknown micronutrients are never treated as starvation.
        var fuel = Math.Clamp((body.GlycogenEnergyKJ + body.GutEnergyKJ) / profile.GlycogenCapacityKJ, 0, 1);
        var hunger = Math.Clamp((.2 - fuel) / .2, 0, 1);
        return Math.Max(dehydration, hunger);
    }
    public static double FatigueRiseMultiplier(BodyState body, BodyProfile profile) => 1 + Stress(body, profile);
    public static double FatigueRecoveryMultiplier(BodyState body, BodyProfile profile)
        => .6 + .4 * Math.Clamp((body.GlycogenEnergyKJ + body.GutEnergyKJ) / profile.GlycogenCapacityKJ, 0, 1);
    public static double AlcoholSleepRecoveryMultiplier(double alcoholBurden, double nativeAlcohol)
    {
        var alcohol = Math.Max(double.IsFinite(alcoholBurden) ? Math.Clamp(alcoholBurden, 0, 1) : 0,
            double.IsFinite(nativeAlcohol) ? Math.Clamp(nativeAlcohol, 0, 1.1) : 0);
        return 1 + .5 * Math.Clamp((alcohol - .5) / .6, 0, 1);
    }
    public static double SleepRiseMultiplier(BodyState body, BodyProfile profile)
    {
        var highPressure = Math.Clamp((body.SleepPressure - .7) / .2, 0, 1);
        highPressure *= highPressure * (3 - 2 * highPressure);
        return 1 + Stress(body, profile) * (.1 + .65 * highPressure);
    }
    public static double FatigueMovementPenalty(double fatigue) => fatigue <= .6 ? 0
        : fatigue <= .8 ? .05 * (fatigue - .6) / .2
        : fatigue <= .9 ? .05 + .05 * (fatigue - .8) / .1
        : .10 + .05 * Math.Clamp((fatigue - .9) / .1, 0, 1);
    // Tea offsets only the visual and involuntary eye response. Fatigue, debt and work use raw pressure.
    public static double TeaOffset(FrameworkState state, double now) =>
        state.TeaPeakOffset * Math.Clamp((state.TeaUntilBioSeconds - now) / state.TeaFadeSeconds, 0, 1);

    public static FrameworkState DrinkTea(FrameworkState state, double now, double litres, string quality,
        double sleepPressureRiseSeconds)
    {
        if (!double.IsFinite(now) || now < state.NextTeaBioSeconds || now < state.TeaUntilBioSeconds
            || !double.IsFinite(litres) || litres < .05 || !BodyProfile.In(sleepPressureRiseSeconds, 60, 1e8)) return state;
        var peak = quality switch { "plain" => .06, "fine" => .08, "mulled" => .10, _ => 0 };
        if (peak == 0) return state;
        // One dose lasts as long as waking would take to accumulate its offset. Leave a further
        // two pressure points between doses, even if sleep ends the effect early.
        peak *= Math.Min(1, litres / .25);
        var duration = peak * sleepPressureRiseSeconds;
        var until = now + duration;
        return state with {
            TeaPeakOffset = peak,
            TeaFadeSeconds = duration / 4,
            TeaUntilBioSeconds = until,
            NextTeaBioSeconds = until + .02 * sleepPressureRiseSeconds
        };
    }

    public static FrameworkState Advance(FrameworkState state, BodyState body, bool sleeping)
    {
        if (sleeping) return state with { SleepBlurSeverity = 0, AlertnessReliefUntilBioSeconds = 0, TeaUntilBioSeconds = 0 };
        return state with { SleepBlurSeverity = Math.Min(.15, Math.Max(0, body.SleepPressure - TeaOffset(state, body.ElapsedBioSeconds) - .9) * 1.5) };
    }
    public static FrameworkState Relieve(FrameworkState state, double bioSeconds) => state with {
        AlertnessReliefUntilBioSeconds = bioSeconds + IntakeReliefSeconds };
}
