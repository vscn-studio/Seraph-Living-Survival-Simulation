using HarmonyLib;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace Seraph.Server;

/// <summary>Optional, late-bound treatment adapter. Herbal Infusions remains an independent mod.</summary>
internal sealed class HerbalInfusionsCompatibility : IDisposable
{
    private const string HarmonyId = "vsslssmod.herbalinfusions";
    private readonly Harmony harmony = new(HarmonyId);
    private bool installed;

    internal HerbalInfusionsCompatibility(ICoreServerAPI api)
    {
        if (!api.ModLoader.IsModEnabled("herbalinfusions")) return;

        try
        {
            var type = AccessTools.TypeByName("HerbalInfusions.BuffManager");
            var tincture = type is null ? null : AccessTools.Method(type, "ApplyTincture", [typeof(EntityAgent), typeof(string)]);
            var poultice = type is null ? null : AccessTools.Method(type, "ApplyPoultice", [typeof(EntityAgent), typeof(string)]);
            if (tincture is null || poultice is null || tincture.ReturnType != typeof(void) || poultice.ReturnType != typeof(void))
            {
                api.Logger.Warning("[vsslssmod] Herbal Infusions was detected, but its treatment hooks do not match the supported API. Integration disabled.");
                return;
            }

            harmony.Patch(tincture, postfix: new HarmonyMethod(typeof(HerbalInfusionsCompatibility), nameof(TinctureApplied)));
            harmony.Patch(poultice, postfix: new HarmonyMethod(typeof(HerbalInfusionsCompatibility), nameof(PoulticeApplied)));
            installed = true;
            var drink = AccessTools.Method(type!, "ApplyDrink", [typeof(EntityAgent), typeof(ItemStack), typeof(float), typeof(float)]);
            if (drink?.ReturnType == typeof(void))
                harmony.Patch(drink, postfix: new HarmonyMethod(typeof(HerbalInfusionsCompatibility), nameof(DrinkApplied)));
            else api.Logger.Warning("[vsslssmod] Herbal Infusions drink callback unavailable. Tea integration disabled.");
            api.Logger.Notification("[vsslssmod] Herbal Infusions treatment integration enabled.");
        }
        catch (Exception ex)
        {
            harmony.UnpatchAll(HarmonyId);
            api.Logger.Warning("[vsslssmod] Herbal Infusions treatment integration disabled: {0}", ex.Message);
        }
    }

    // ApplyDrink runs after the liquid has actually been consumed. Never consume another portion.
    private static void DrinkApplied(EntityAgent __0, ItemStack __1, float __2)
    {
        if (__0 is not EntityPlayer { World.Side: EnumAppSide.Server } player
            || __1?.Collectible?.Code is not { Domain: "herbalinfusions" } code) return;
        try
        {
            if (TeaQuality(code) is { } quality)
                player.Api.ModLoader.GetModSystem<SeraphModSystem>()?.Server?.ApplyTea(player, __2, quality);
        }
        catch (Exception ex)
        {
            player.Api.Logger.Warning("[vsslssmod] Herbal tea effect skipped: {0}", ex.Message);
        }
    }

    internal static string? TeaQuality(AssetLocation code) =>
        code.Domain == "herbalinfusions" && code.Path.Split('-') is ["teaportion",
            "wilddaisy" or "horsetail" or "cowparsley" or "heather" or "mugwort" or "catmint" or "goldenpoppy"
            or "cornflower" or "edelweiss" or "licorice" or "fennel" or "resin" or "mushroom",
            ("plain" or "fine" or "mulled") and var quality] ? quality : null;

    private static void TinctureApplied(object[] __args) => Apply(__args, TreatmentRoute.Oral);
    private static void PoulticeApplied(object[] __args) => Apply(__args, TreatmentRoute.Topical);

    private static void Apply(object[] args, TreatmentRoute route)
    {
        if (args.Length != 2 || args[0] is not EntityAgent { World.Side: EnumAppSide.Server } entity
            || args[1] is not string herb) return;
        try
        {
            entity.Api.ModLoader.GetModSystem<SeraphModSystem>()?.Server?.ApplyHerbalInfusion(entity, herb, route);
        }
        catch (Exception ex)
        {
            entity.Api.Logger.Warning("[vsslssmod] Herbal Infusions treatment was skipped: {0}", ex.Message);
        }
    }

    internal static TreatmentDefinition? Definition(string herb, TreatmentRoute route) => (herb, route) switch
    {
        // The established horsetail healing buff supports modest, recovery-phase aid for wound infections.
        ("horsetail", TreatmentRoute.Oral) => new()
        {
            Id = "horsetail-tincture",
            Group = "herbalinfusions-horsetail",
            Route = TreatmentRoute.Oral,
            Pathogens = ["wound-staph", "wound-local"],
            DelaySeconds = 0,
            DurationSeconds = 1800,
            RecoveryBonus = .15
        },
        // A poultice works on one contaminated Seraph wound and does not act as a systemic antibiotic.
        ("horsetail", TreatmentRoute.Topical) => new()
        {
            Id = "horsetail-poultice",
            Group = "herbalinfusions-horsetail-poultice",
            Route = TreatmentRoute.Topical,
            Symptoms = ["pain"],
            DelaySeconds = 0,
            DurationSeconds = 3600,
            Relief = .1,
            WoundRepair = .1,
            CleanFraction = .15,
            RequiresWound = true
        },
        _ => null
    };

    public void Dispose()
    {
        if (installed) harmony.UnpatchAll(HarmonyId);
        installed = false;
    }
}
