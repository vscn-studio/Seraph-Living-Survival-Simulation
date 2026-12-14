namespace Seraph.Core.Framework;

// Only call with the quality of the current sleeping interval, never the last saved efficiency.
public readonly record struct SleepBenefits(double DiseaseRecovery, double Filtration)
{
    public static SleepBenefits FromQuality(double quality)
    {
        var strength = Math.Clamp((quality - .65) / .35, 0, 1);
        return new(.20 * strength, .15 * strength);
    }
}
