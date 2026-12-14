using Seraph.Network;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Seraph.Client;

internal static class BedRestText
{
    internal static string Describe(Block bed, ServerSnapshot? snapshot)
    {
        if (snapshot?.BedRest is not { } rest) return Lang.Get("vsslssmod:bed-rest-waiting");
        var conditions = new SleepConditions(rest.EnvironmentEfficiency, rest.TreatmentSupport,
            (SleepFactors)rest.SleepFactors, (SleepAdmission)rest.SleepAdmission);
        var surface = BedRestProperties.Quality(bed);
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
            + (reason.Length > 0 ? "\n" + reason : "");
    }
}
