using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Seraph.World;

// The existing machines already accept chute transfers. Their discharge, however, is
// an item entity. Only intercept their own ejection methods, never global item spawns.
internal sealed class TimberMillCompatibility : IDisposable
{
    private readonly Harmony patches = new("vsslssmod.timber-outlets");

    internal TimberMillCompatibility(ICoreAPI api)
    {
        var mod = api.ModLoader.GetMod("immersivewoodworking");
        if (mod == null) return;
        try
        {
            Attach("Sawmill", "CompletePass", "EjectBatch", nameof(SawBatch));
            Attach("Chopper", "CompletePass", "EjectBatch", nameof(ChopBatch));
            Attach("Debarker", "CompleteDebark", "EjectDebarked", nameof(DebarkBatch));
            api.Logger.Notification("[vsslssmod] Woodworking collectors connected to sawmill, chopper and debarker.");
        }
        catch (Exception ex)
        {
            Dispose();
            api.Logger.Warning("[vsslssmod] Unsupported woodworking outlets: {0}", ex.Message);
        }

        void Attach(string name, string finish, string eject, string prefix)
        {
            var fullName = "ImmersiveWoodworking.BlockEntity" + name;
            var type = mod.Systems.Select(s => s.GetType().Assembly.GetType(fullName)).FirstOrDefault(t => t != null)
                ?? throw new TypeLoadException(fullName);
            var commit = AccessTools.DeclaredMethod(type, finish, Type.EmptyTypes) ?? throw new MissingMethodException(fullName, finish);
            var discharge = AccessTools.DeclaredMethod(type, eject, [typeof(ItemStack), name == "Debarker" ? typeof(ItemStack) : typeof(int)])
                ?? throw new MissingMethodException(fullName, eject);
            patches.Patch(commit, prefix: new HarmonyMethod(typeof(TimberMillCompatibility), nameof(CanFinish)));
            patches.Patch(discharge, prefix: new HarmonyMethod(typeof(TimberMillCompatibility), prefix));
        }
    }

    internal static (BlockPos main, BlockPos? bark) Outlets(BlockPos anchor, BlockFacing facing, string kind)
    {
        // IW's side points towards the infeed. Convert the two local debarker
        // ejection coordinates to the floor cells immediately outside its footprint.
        var side = BlockFacing.HORIZONTALS[(facing.Index + 1) % 4];
        return kind switch
        {
            "sawmill" => (anchor.AddCopy(facing.Opposite, 2), null),
            "debarker" => (anchor.AddCopy(facing.Opposite, 2).Add(side), anchor.AddCopy(side, 2)),
            _ => (anchor.AddCopy(facing.Opposite), null)
        };
    }

    private static (BlockEntityTimberLine? main, BlockEntityTimberLine? bark) Collectors(BlockEntity mill)
    {
        if (mill.Api.Side != EnumAppSide.Server) return default;
        var (main, bark) = Outlets(mill.Pos, BlockFacing.FromCode(mill.Block.Variant["side"]), mill.Block.FirstCodePart());
        return (Find(main), bark == null ? null : Find(bark));

        BlockEntityTimberLine? Find(BlockPos pos)
        {
            if (mill.Api.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityTimberLine { Station: TimberStation.Collector, IsAssembled: true } bin)
                return null;
            return LoggingTrunks.SameClaims(mill.Api.World, mill.Pos, pos) ? bin : null;
        }
    }

    // Called before IW clears its input or wears the cutting tool. Retrying a blocked
    // batch must not roll the bark twice or generate a second log.
    private static bool CanFinish(BlockEntity __instance)
    {
        var (main, bark) = Collectors(__instance);
        if (main == null && bark == null) return true;
        if (__instance.Block.FirstCodePart() != "debarker") return main!.FreeBins > 0;
        if (main == null || bark == null) return (main ?? bark)!.FreeBins >= 2;
        return main.FreeBins > 0 && bark.FreeBins > 0;
    }

    private static bool SawBatch(BlockEntity __instance, ItemStack __0, int __1)
        => Collectors(__instance).main?.StoreBatch(__0, __1) != true;

    // The chopper's second parameter is the number of dropped stacks, not its yield.
    private static bool ChopBatch(BlockEntity __instance, ItemStack __0)
        => Collectors(__instance).main?.StoreBatch(__0, __0.StackSize) != true;

    private static bool DebarkBatch(BlockEntity __instance, ItemStack __0, ItemStack? __1)
    {
        var (main, bark) = Collectors(__instance);
        if (main == null && bark == null) return true;
        var logs = main ?? bark!;
        if (!logs.StoreBatch(__0, __0.StackSize)) return true;
        if (__1 != null && !(bark ?? logs).StoreBatch(__1, __1.StackSize))
            __instance.Api.World.SpawnItemEntity(__1, logs.Pos.ToVec3d().Add(.5, 1, .5));
        return false;
    }

    public void Dispose() => patches.UnpatchAll(patches.Id);
}
