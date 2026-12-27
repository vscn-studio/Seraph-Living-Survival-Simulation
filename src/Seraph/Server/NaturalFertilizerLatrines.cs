using HarmonyLib;
using Seraph.Core.Framework;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace Seraph.Server;

// Natural Fertilizer places a block directly, so no falling item ever reaches the plate.
internal sealed class NaturalFertilizerLatrines : IDisposable
{
    private const string Id = "vsslssmod.latrines";
    private readonly Harmony? harmony;

    internal NaturalFertilizerLatrines(ICoreServerAPI api)
    {
        if (!api.ModLoader.IsModEnabled("naturalfertilizer")) return;
        try
        {
            var type = AccessTools.TypeByName("naturalfertilizer.EntityBehaviorDefecate");
            if (type is null || !typeof(EntityBehavior).IsAssignableFrom(type)
                || AccessTools.Field(type, "dungBase")?.FieldType != typeof(string)
                || AccessTools.DeclaredMethod(type, "Defecate", Type.EmptyTypes) is not { IsStatic: false } target
                || target.ReturnType != typeof(void)) throw new MissingMethodException("Natural Fertilizer Defecate");
            harmony = new(Id);
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(NaturalFertilizerLatrines), nameof(BeforeDefecate)));
        }
        catch (Exception ex)
        {
            api.Logger.Warning("[vsslssmod] Natural Fertilizer latrine integration unavailable: {0}", ex.GetBaseException().Message);
        }
    }

    private static bool BeforeDefecate(EntityBehavior __instance, string ___dungBase)
    {
        var animal = __instance.entity;
        if (animal.World.Side != EnumAppSide.Server || !animal.Attributes.GetBool("naturalfertilizer:canDefecate")
            || LatrineOutlet.UnderFeet(animal.World.BlockAccessor, animal.Pos.AsBlockPos) is not { } latrine) return true;
        var server = animal.Api.ModLoader.GetModSystem<SeraphModSystem>()?.Server;
        if (server is null || server.InteractionConfig.Mode != "survival" || !server.InteractionConfig.EnableDefecation) return true;
        var delivered = false;
        try
        {
            delivered = server.TryDepositAnimalWaste(latrine, ___dungBase);
        }
        catch (Exception ex)
        {
            animal.World.Logger.Warning("[vsslssmod] Animal latrine deposit failed at {0}: {1}", latrine.Pos, ex.Message);
        }
        // Keep the mod's one-game-hour retry on an obstructed target. Only complete a successful deposit once.
        if (delivered) animal.Attributes.SetBool("naturalfertilizer:canDefecate", false);
        animal.Attributes.SetDouble("naturalfertilizer:nextDefecationHour", delivered ? -1 : animal.World.Calendar.TotalHours + 1);
        return false;
    }

    public void Dispose() => harmony?.UnpatchAll(Id);
}

internal sealed partial class ServerCoordinator
{
    internal bool TryDepositAnimalWaste(BlockEntityLatrine latrine, string dungBase)
    {
        var outlet = LatrineOutlet.Resolve(api.World, latrine.Pos, PreferredManureStorage());
        if (outlet is null || api.World.Claims.Get(outlet.Position).Any(claim => !claim.PositionInside(latrine.Pos))) return false;
        // Stage-one drops average one untagged manure item (100 g), or half for small animals and birds.
        var grams = dungBase is "naturalfertilizer:smallpoop" or "naturalfertilizer:chickenpoop" ? 50 : 100;
        return outlet.TryAdd(api.World, 1, PathogenLoads.Empty, grams);
    }
}
