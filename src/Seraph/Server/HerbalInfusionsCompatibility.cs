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
            api.Logger.Notification("[vsslssmod] Herbal Infusions treatment integration enabled.");
        }
        catch (Exception ex)
        {
            harmony.UnpatchAll(HarmonyId);
            api.Logger.Warning("[vsslssmod] Herbal Infusions treatment integration disabled: {0}", ex.Message);
        }
    }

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
