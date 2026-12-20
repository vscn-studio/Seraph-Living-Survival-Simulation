using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;
using Seraph.Server;
using Vintagestory.API.Server;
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
        var tincture = buffs.GetMethod("ApplyTincture", [typeof(EntityAgent), typeof(string), typeof(ItemStack)])
            ?? buffs.GetMethod("ApplyTincture", [typeof(EntityAgent), typeof(string)])!;
        var poultice = AccessTools.Method(buffs, "ApplyPoultice", [typeof(EntityAgent), typeof(string)])!;
        Require(tincture.ReturnType == typeof(void) && poultice.ReturnType == typeof(void),
            "Herbal Infusions callbacks changed return type.");

        var adapter = mod.GetType("Seraph.Server.HerbalInfusionsCompatibility", true)!;
        var warnings = 0;
        var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (m, _) => { if (m.Name == "Warning") warnings++; return null; });
        var loader = (IModLoader)RoutingProxy.Make(typeof(IModLoader), (m, _) => m.Name == "IsModEnabled");
        var api = (ICoreServerAPI)RoutingProxy.Make(typeof(ICoreServerAPI), (m, _) => m.Name == "get_ModLoader" ? loader : logger);
        bool Bound(MethodInfo target) => Harmony.GetPatchInfo(target)?.Postfixes.Count(p => p.owner == "vsslssmod.herbalinfusions") == 1;
        using (var bridge = new HerbalInfusionsCompatibility(api))
            Require(warnings == 0 && Bound(tincture) && Bound(poultice) && Bound(drink), "Actual Herbal Infusions endpoints were not bound once.");
        Require(!Bound(tincture) && !Bound(drink) && !Bound(poultice), "Herbal integration survived disposal.");
        loader = (IModLoader)RoutingProxy.Make(typeof(IModLoader), (_, _) => false);
        using (var bridge = new HerbalInfusionsCompatibility(api))
        {
            bridge.Install(typeof(LegacyPartial), logger);
            Require(warnings == 1 && Bound(typeof(LegacyPartial).GetMethod("ApplyTincture")!)
                && Bound(typeof(LegacyPartial).GetMethod("ApplyDrink")!), "Missing poultice disabled legacy tincture or tea.");
            new LegacyPartial().ApplyTincture(null!, "horsetail");
        }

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

    private sealed class LegacyPartial
    {
        public void ApplyTincture(EntityAgent entity, string herb) { }
        public void ApplyDrink(EntityAgent entity, ItemStack stack, float litres, float before) { }
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new Exception(message); }
}
