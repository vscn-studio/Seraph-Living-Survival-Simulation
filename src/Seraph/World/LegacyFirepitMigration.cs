using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.World;

/// <summary>Convert the retired surrounds in old saves without reassigning any native block IDs.</summary>
internal sealed class LegacyFirepitMigration : IDisposable
{
    private readonly Harmony harmony = new("vsslssmod.legacyfirepit");

    internal static LegacyFirepitMigration? Attach(IWorldAccessor world)
    {
        // The game retains missing blocks under their saved IDs. Both IDs already
        // exist in these saves, so renaming one in the global ID table is unsafe.
        foreach (var state in new[] { "cold", "lit", "extinct" })
            if (world.GetBlock(new AssetLocation("vsslssmod", "stonefirepit-" + state)) is { IsMissing: true })
                return new LegacyFirepitMigration();
        return null;
    }

    private LegacyFirepitMigration()
    {
        try
        {
            harmony.Patch(AccessTools.Method(typeof(BlockEntityFirepit), nameof(BlockEntityFirepit.Initialize)),
                prefix: new(typeof(LegacyFirepitMigration), nameof(RestorePlaced)));
            harmony.Patch(AccessTools.Method(typeof(ItemStack), nameof(ItemStack.ResolveBlockOrItem)),
                postfix: new(typeof(LegacyFirepitMigration), nameof(RestoreStack)));
        }
        catch { Dispose(); throw; }
    }

    private static BlockFirepit? Replacement(Block? old, IWorldAccessor world)
    {
        if (old is not { IsMissing: true, Code.Domain: "vsslssmod" } || world.Side != EnumAppSide.Server) return null;
        var path = old.Code.Path switch
        {
            "stonefirepit-cold" => "firepit-cold",
            "stonefirepit-lit" => "firepit-lit",
            "stonefirepit-extinct" => "firepit-extinct",
            _ => null
        };
        return path != null ? world.GetBlock(new AssetLocation("game", path)) as BlockFirepit : null;
    }

    internal static void RestorePlaced(BlockEntityFirepit __instance, ICoreAPI api)
    {
        if (Replacement(__instance.Block, api.World) is not { } target) return;
        var blocks = api.World.BlockAccessor;
        var pos = __instance.Pos;
        if (blocks.GetBlock(pos, BlockLayersAccess.Solid).Id != __instance.Block.Id
            || blocks.GetBlockEntity(pos) != __instance) return;

        // The saved entity is already a native Firepit with its inventory and
        // timers restored. Bind its normal behaviors before Initialize runs.
        __instance.CreateBehaviors(target, api.World);
        blocks.ExchangeBlock(target.Id, pos);
    }

    private static void RestoreStack(ItemStack __instance, IWorldAccessor resolver)
    {
        if (__instance.Class != EnumItemClass.Block || Replacement(__instance.Block, resolver) is not { } target) return;
        __instance.SetFrom(new ItemStack(target, __instance.StackSize) { Attributes = __instance.Attributes });
    }

    public void Dispose() => harmony.UnpatchAll(harmony.Id);
}
