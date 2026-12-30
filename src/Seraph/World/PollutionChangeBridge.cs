using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.World;

/// <summary>Invalidate source snapshots on container edits and moving dropped waste.</summary>
internal sealed class PollutionChangeBridge : IDisposable
{
    private sealed class ContentStamp { internal int Value; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockEntityContainer, ContentStamp> Contents = new();
    private readonly Harmony harmony = new("vsslssmod.pollution-changes");
    internal PollutionChangeBridge()
    {
        harmony.Patch(AccessTools.Method(typeof(BlockEntity), nameof(BlockEntity.MarkDirty)),
            postfix: new(typeof(PollutionChangeBridge), nameof(Dirty)));
        harmony.Patch(AccessTools.Method(typeof(EntityItem), nameof(EntityItem.OnGameTick)),
            prefix: new(typeof(PollutionChangeBridge), nameof(BeforeMove)),
            postfix: new(typeof(PollutionChangeBridge), nameof(AfterMove)));
    }
    private static void Dirty(BlockEntity __instance)
    {
        if (__instance.Api?.Side != EnumAppSide.Server || __instance is not BlockEntityContainer container) return;
        var stamp = Contents.GetOrCreateValue(container);
        var value = SourceStamp(container);
        if (stamp.Value == value) return;
        stamp.Value = value;
        // Temperature/mesh updates with unchanged contents are not terrain edits.
        WaterQuality.InvalidateSource(__instance.Api.World, __instance.Pos);
    }
    internal static int SourceStamp(BlockEntityContainer container)
    {
        if (container.Inventory is not { } inventory) return 0;
        var hash = new HashCode();
        var relevant = false;
        foreach (var slot in inventory)
        {
            var stack = slot.Itemstack;
            if (!OrganicPollutionSource.PotentialWaste(stack)) continue;
            relevant = true;
            hash.Add(stack!.Collectible.Code); hash.Add(stack.StackSize);
            hash.Add(stack.Attributes.GetString(PathogenMetadata.Key));
        }
        var burning = container is BlockEntityFirepit { IsBurning: true };
        if (!relevant && !burning) return 0;
        hash.Add(burning); hash.Add(OrganicPollutionSource.Containment(container));
        return hash.ToHashCode();
    }
    private static void BeforeMove(EntityItem __instance, out BlockPos? __state)
        => __state = __instance.World?.Side == EnumAppSide.Server && OrganicPollutionSource.PotentialWaste(__instance.Itemstack) ? __instance.Pos.AsBlockPos : null;
    private static void AfterMove(EntityItem __instance, float dt, BlockPos? __state)
    {
        NativeCropPollution.RinseDropped(__instance, dt);
        if (__state is null || __instance.Pos.AsBlockPos.Equals(__state)) return;
        WaterQuality.InvalidateSource(__instance.World, __state);
        WaterQuality.InvalidateSource(__instance.World, __instance.Pos.AsBlockPos);
    }
    public void Dispose() => harmony.UnpatchAll(harmony.Id);
}
