using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;
using Seraph.Core.Framework;
using Vintagestory.API.Common;

internal static class HerbalInfusionsChecks
{
    internal static void Run(Assembly mod, string assemblyPath)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var herbal = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        var buffs = herbal.GetType("HerbalInfusions.BuffManager", true)!;
        var drink = AccessTools.Method(buffs, "ApplyDrink", [typeof(EntityAgent), typeof(ItemStack), typeof(float), typeof(float)])!;
        var tincture = AccessTools.Method(buffs, "ApplyTincture", [typeof(EntityAgent), typeof(string)])!;
        var poultice = AccessTools.Method(buffs, "ApplyPoultice", [typeof(EntityAgent), typeof(string)])!;
        Require(tincture.ReturnType == typeof(void) && poultice.ReturnType == typeof(void),
            "Herbal Infusions callbacks changed return type.");

        var adapter = mod.GetType("Seraph.Server.HerbalInfusionsCompatibility", true)!;
        var tincturePostfix = adapter.GetMethod("TinctureApplied", All)!;
        var poulticePostfix = adapter.GetMethod("PoulticeApplied", All)!;
        var patch = new Harmony("vsslssmod.herbalinfusions.contract-test");
        try
        {
            patch.Patch(drink, postfix: new HarmonyMethod(adapter.GetMethod("DrinkApplied", All)!));
            Require(Harmony.GetPatchInfo(drink)?.Postfixes.Any(p => p.owner == patch.Id) == true,
                "Tea hook did not bind to the consumed drink endpoint.");
            patch.Patch(tincture, postfix: new HarmonyMethod(tincturePostfix));
            patch.Patch(poultice, postfix: new HarmonyMethod(poulticePostfix));
            Require(Harmony.GetPatchInfo(tincture)?.Postfixes.Any(p => p.owner == patch.Id) == true
                && Harmony.GetPatchInfo(poultice)?.Postfixes.Any(p => p.owner == patch.Id) == true,
                "Herbal Infusions callbacks were not attached to the consumed-dose endpoints.");
        }
        finally { patch.UnpatchAll(patch.Id); }

        foreach (var quality in new[] { "plain", "fine", "mulled" })
            Require(Seraph.Server.HerbalInfusionsCompatibility.TeaQuality(new("herbalinfusions:teaportion-catmint-" + quality)) == quality,
                "Supported tea quality missing.");
        foreach (var code in new[] { "game:teaportion-catmint-plain", "herbalinfusions:teawineportion-catmint-fine",
            "herbalinfusions:teaportion-unknown-plain", "herbalinfusions:tincture-catmint", "herbalinfusions:teaportion-heather-stale" })
            Require(Seraph.Server.HerbalInfusionsCompatibility.TeaQuality(new(code)) is null, "Invalid tea " + code);
        Console.WriteLine("PASS actual Herbal Infusions ApplyDrink signature, tea grades and alcohol exclusions");
        var definition = adapter.GetMethod("Definition", All)!;
        TreatmentDefinition Resolve(string herb, TreatmentRoute route) =>
            (TreatmentDefinition)definition.Invoke(null, [herb, route])!;
        var oral = Resolve("horsetail", TreatmentRoute.Oral);
        Require(oral.Pathogens.SequenceEqual(["wound-staph", "wound-local"])
            && oral.DurationSeconds == 1800 && oral.RecoveryBonus == .15
            && oral.Validate() is null, "Horsetail tincture balance or disease targeting changed.");
        var topical = Resolve("horsetail", TreatmentRoute.Topical);
        Require(topical.RequiresWound && topical.Pathogens.Length == 0
            && topical.DurationSeconds == 3600 && topical.CleanFraction == .15
            && topical.WoundRepair == .1 && topical.Validate() is null,
            "Horsetail poultice must remain a modest, wound-local treatment.");
        Require(definition.Invoke(null, ["mugwort", TreatmentRoute.Oral]) is null,
            "An herb without a disease-treatment rationale received an invented cure.");
        Console.WriteLine("PASS installed Herbal Infusions consumed tincture/poultice hooks and balanced, wound-scoped treatment definitions");
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new Exception(message); }
}
