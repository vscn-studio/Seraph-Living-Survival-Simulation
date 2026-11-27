using Seraph.Core.Framework;
using Seraph.Core.State;

internal static class ColdExposureChecks
{
    public static void RegionalFrostbite()
    {
        var kernel = new FrameworkKernel();
        // Regional frostbite must follow the exposed local environment even when mean skin temperature remains warm.
        var body = BodyState.Create() with { SkinTemperatureC = 20 };
        var uncovered = EnvironmentSample.Neutral with
        {
            AirTemperatureC = -15,
            DampSkin = true,
            ColdExposureByRegion = new Dictionary<string, double> { ["left-foot"] = 1 }
        };
        var state = FrameworkState.Create("cold-test");
        for (var i = 0; i < 700 && state.Wounds.Length == 0; i++)
            state = ColdExposure.Advance(kernel, state, body, BodyProfile.Default, uncovered, 8);
        if (!state.Wounds.Any(w => w.Kind == WoundKind.Frostbite && w.Region == "left-foot"))
            throw new Exception("Sustained severe exposure failed to create a regional frostbite wound.");

        var atRisk = FrameworkState.Create("protected-cold-test") with {
            ColdExposureByRegion = new Dictionary<string, double> { ["left-foot"] = 1.01 } };
        foreach (var sample in new[] {
            uncovered with { AirTemperatureC = 0, WindSpeedMps = 30 },
            uncovered with { AirTemperatureC = 3, WindSpeedMps = 30 },
            uncovered with { ColdExposureByRegion = new Dictionary<string, double> { ["left-foot"] = 0 } }
        })
        {
            var recovering = ColdExposure.Advance(kernel, atRisk, body, BodyProfile.Default, sample, 8);
            if (recovering.Wounds.Length != 0 || recovering.ColdExposureByRegion["left-foot"] >= 1.01)
                throw new Exception("Clothing or non-freezing air failed to reduce saved exposure safely.");
        }
        var mild = ColdExposure.Advance(kernel, FrameworkState.Create("just-freezing"), body, BodyProfile.Default,
            uncovered with { AirTemperatureC = -.1 }, 8);
        if (mild.ColdExposureByRegion["left-foot"] <= 0 || mild.Wounds.Length != 0)
            throw new Exception("Mild subzero exposure should build risk gradually.");

        if (DiseaseSyndromes.Kit("common-cold") != SymptomKit.CommonCold
            || !Pathogens.Airborne("common-cold") || Pathogens.Airborne("respiratory") is false)
            throw new Exception("Common cold was merged with fever or lost airborne transmission.");
    }
}
