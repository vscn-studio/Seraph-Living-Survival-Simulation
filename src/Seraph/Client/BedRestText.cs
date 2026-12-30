using Seraph.Core.Simulation;
using Seraph.Network;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Seraph.Client;

internal static class BedRestText
{
    internal static string Describe(Block bed, ServerSnapshot? snapshot) =>
        DescribeSurface(BedRestProperties.Surface(bed), snapshot);

    internal static string DescribeSurface(SleepSurface bed, ServerSnapshot? snapshot)
    {
        if (snapshot?.BedRest is not { } rest) return Lang.Get("vsslssmod:bed-rest-waiting");
        var conditions = new SleepConditions(rest.EnvironmentEfficiency, rest.TreatmentSupport,
            (SleepFactors)rest.SleepFactors, (SleepAdmission)rest.SleepAdmission) {
            FeelsLikeC = rest.FeelsLikeC, BodyFactor = rest.BodyFactor,
            EnvironmentBase = rest.EnvironmentBase, AirExchange = rest.AirExchange
        }.WithBedding(bed);
        var surface = bed.Quality;
        var efficiency = conditions.Quality(surface);
        var reason = conditions.Status is SleepAdmission.Ready or SleepAdmission.Vanilla ? ""
            : Lang.Get("vsslssmod:" + BedRestProperties.Reason(conditions.Status));
        if (efficiency <= 0) return reason.Length > 0 ? reason : Lang.Get("vsslssmod:bed-rest-blocked");
        var pressureRate = efficiency * rest.PressureRecoveryPerGameHour;
        var fatigueRate = efficiency * rest.FatigueRecoveryPerGameHour;
        if (!double.IsFinite(pressureRate) || pressureRate <= 0 || !double.IsFinite(fatigueRate) || fatigueRate < 0)
            return Lang.Get("vsslssmod:bed-rest-waiting");
        return Lang.Get("vsslssmod:bed-rest-rates", 100 * pressureRate, 100 * fatigueRate, 100 * efficiency)
            + "\n" + BedRestProperties.Details(surface, conditions.Factors, efficiency, rest.ClinicalBenefits)
            + (bed.InsulationClo > 0 ? "\n" + Lang.Get("vsslssmod:bed-bedding", bed.InsulationClo, bed.Breathability * 100) : "")
            + (reason.Length > 0 ? "\n" + reason : "");
    }
}
