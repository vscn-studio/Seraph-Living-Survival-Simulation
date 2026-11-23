using Seraph.Core.State;

namespace Seraph.Core.Framework;

public sealed record ThermalAdaptationOptions
{
    public double TrainingHours { get; init; } = 168;
    public double DecayHalfLifeHours { get; init; } = 72;
    public string? Validate() => !BodyProfile.In(TrainingHours, 1, 10000)
        || !BodyProfile.In(DecayHalfLifeHours, 1, 10000) ? "Invalid thermal adaptation duration." : null;
}

public static class ThermalAdaptation
{
    public static double HotDemand(BodyState body, BodyProfile profile, double feverRiseC = 0) => Math.Max(0,
        body.CoreTemperatureC - (profile.ReferenceCoreTemperatureC + feverRiseC)
        + .1 * Math.Max(0, body.SkinTemperatureC - profile.ReferenceSkinTemperatureC));
    public static double ColdDemand(BodyState body, BodyProfile profile, double feverRiseC = 0)
    {
        var coreError = body.CoreTemperatureC - (profile.ReferenceCoreTemperatureC + feverRiseC);
        // Cold skin anticipates cooling but cannot drive shivering hyperthermia.
        // Fade out over 0.5 C above the current setpoint, including a raised fever target.
        return Math.Max(0, -coreError + .1 * (profile.ReferenceSkinTemperatureC - body.SkinTemperatureC))
            * ColdSkinWeight(coreError);
    }
    public static double ColdSkinWeight(double coreError) => Math.Clamp(1 - Math.Max(0, coreError) / .5, 0, 1);
    public static FrameworkState Advance(FrameworkState state, BodyState body, BodyProfile profile, double seconds, ThermalAdaptationOptions options)
    {
        double Settle(double value, bool demand) => demand
            ? 1 - (1 - value) * Math.Exp(-seconds / (options.TrainingHours * 3600))
            : value * Math.Exp(-Math.Log(2) * seconds / (options.DecayHalfLifeHours * 3600));
        return state with {
            HeatAdaptation = Settle(state.HeatAdaptation, HotDemand(body, profile) > .05 && DiseaseSyndromes.FeverSetpointC(state) <= 37),
            ColdAdaptation = Settle(state.ColdAdaptation, ColdDemand(body, profile) > .05) };
    }
}
