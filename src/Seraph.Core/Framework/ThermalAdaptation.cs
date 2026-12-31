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
    internal static (double CoreError, double SkinDrive, double Demand) Response(
        BodyState body, BodyProfile profile, double feverRiseC)
    {
        var coreError = body.CoreTemperatureC - (profile.ReferenceCoreTemperatureC + feverRiseC);
        var skinError = body.SkinTemperatureC - profile.ReferenceSkinTemperatureC;
        // Share one signed demand so cold skin cannot trigger shivering and sweating together.
        // Its cold signal fades out at 0.5 C above the current (possibly febrile) setpoint.
        var skinDrive = skinError < 0 ? skinError * ColdSkinWeight(coreError) : skinError;
        return (coreError, skinDrive, coreError + .1 * skinDrive);
    }
    public static double HotDemand(BodyState body, BodyProfile profile, double feverRiseC = 0)
        => Math.Max(0, Response(body, profile, feverRiseC).Demand);
    public static double ColdDemand(BodyState body, BodyProfile profile, double feverRiseC = 0)
        => Math.Max(0, -Response(body, profile, feverRiseC).Demand);
    public static double ColdSkinWeight(double coreError) => Math.Clamp(1 - Math.Max(0, coreError) / .5, 0, 1);
    public static FrameworkState Advance(FrameworkState state, BodyState body, BodyProfile profile, double seconds, ThermalAdaptationOptions options)
    {
        double Settle(double value, bool demand) => demand
            ? 1 - (1 - value) * Math.Exp(-seconds / (options.TrainingHours * 3600))
            : value * Math.Exp(-Math.Log(2) * seconds / (options.DecayHalfLifeHours * 3600));
        var demand = Response(body, profile, 0).Demand;
        return state with {
            HeatAdaptation = Settle(state.HeatAdaptation, demand > .05 && DiseaseSyndromes.FeverSetpointC(state) <= 37),
            ColdAdaptation = Settle(state.ColdAdaptation, demand < -.05) };
    }
}
