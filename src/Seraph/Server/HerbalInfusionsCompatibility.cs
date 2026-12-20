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

        Install(AccessTools.TypeByName("HerbalInfusions.BuffManager"), api.Logger);
    }

    internal void Install(Type? type, ILogger logger)
    {
        Bind("ApplyTincture", nameof(TinctureApplied), [typeof(EntityAgent), typeof(string), typeof(ItemStack)],
            [typeof(EntityAgent), typeof(string)]);
        Bind("ApplyPoultice", nameof(PoulticeApplied), [typeof(EntityAgent), typeof(string)]);
        Bind("ApplyDrink", nameof(DrinkApplied), [typeof(EntityAgent), typeof(ItemStack), typeof(float), typeof(float)]);

        void Bind(string name, string postfix, params Type[][] signatures)
        {
            try
            {
                var target = signatures.Select(args => type?.GetMethod(name, args))
                    .FirstOrDefault(m => m is { IsStatic: false } && m.ReturnType == typeof(void));
                if (target is null) throw new MissingMethodException("HerbalInfusions.BuffManager", name);
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(HerbalInfusionsCompatibility), postfix));
                installed = true;
                logger.Notification("[vsslssmod] Herbal Infusions {0} enabled.", name);
            }
            catch (Exception ex)
            {
                logger.Warning("[vsslssmod] Herbal Infusions {0} unavailable: {1}", name, ex.GetBaseException().Message);
            }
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

    // Both tincture versions have the same first two arguments. The optional
    // aged stack belongs to Herbal Infusions and must never be consumed again.
    private static void TinctureApplied(EntityAgent __0, string __1) => Apply(__0, __1, TreatmentRoute.Oral);
    private static void PoulticeApplied(EntityAgent __0, string __1) => Apply(__0, __1, TreatmentRoute.Topical);

    private static void Apply(EntityAgent entity, string herb, TreatmentRoute route)
    {
        if (entity is not EntityPlayer { World.Side: EnumAppSide.Server } || herb != "horsetail") return;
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
