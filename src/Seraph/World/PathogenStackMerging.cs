using HarmonyLib;
using Vintagestory.API.Common;

namespace Seraph.World;

/// <summary>Allows otherwise identical food stacks to merge while conserving per-item pathogen dose.</summary>
internal sealed class PathogenStackMerging : IDisposable
{
    private const string PatchId = "vsslssmod.pathogenstackmerge";
    private static readonly Harmony Harmony = new(PatchId);
    private static int owners;

    private sealed record MergeState(ItemStack Incoming, int SinkCount);

    internal PathogenStackMerging()
    {
        if (owners++ > 0) return;
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemStack), nameof(ItemStack.FromBytes), [typeof(BinaryReader)]),
            postfix: new HarmonyMethod(typeof(PathogenMetadata), nameof(PathogenMetadata.ClearLegacyEmpty)));
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.GetMergableQuantity),
                [typeof(ItemStack), typeof(ItemStack), typeof(EnumMergePriority)]),
            transpiler: new HarmonyMethod(typeof(PathogenStackMerging), nameof(MergeComparison)));
        Harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.TryMergeStacks),
                [typeof(ItemStackMergeOperation)]),
            prefix: new HarmonyMethod(typeof(PathogenStackMerging), nameof(MergeStart)),
            postfix: new HarmonyMethod(typeof(PathogenStackMerging), nameof(MergeDone)));
        TroughFoodCompatibility.Patch(Harmony);
    }

    // Keep the native quantity calculation and the decisions of collectible behaviors.
    private static IEnumerable<CodeInstruction> MergeComparison(IEnumerable<CodeInstruction> instructions)
        => Transpilers.MethodReplacer(instructions,
            AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.Equals), [typeof(ItemStack), typeof(ItemStack), typeof(string[])]),
            AccessTools.Method(typeof(PathogenStackMerging), nameof(MergeEquals)));

    private static bool MergeEquals(CollectibleObject collectible, ItemStack sink, ItemStack source, string[] ignored)
    {
        if (collectible.Equals(sink, source, ignored)) return true;
        if (sink.Class != source.Class || sink.Id != source.Id) return false;
        var left = PathogenMetadata.WithoutLoad(sink);
        var right = PathogenMetadata.WithoutLoad(source);
        return (!ReferenceEquals(left, sink) || !ReferenceEquals(right, source)) && collectible.Equals(left, right, ignored);
    }

    private static void MergeStart(ItemStackMergeOperation op, out MergeState? __state)
    {
        __state = null;
        if (op?.SinkSlot.Itemstack is not { } sink || op.SourceSlot.Itemstack is not { } source
            || sink.Collectible is ItemManure // Its override mixes by actual mass after the base merge.
            || !sink.Attributes.HasAttribute(PathogenMetadata.Key) && !source.Attributes.HasAttribute(PathogenMetadata.Key)) return;
        __state = new(source.Clone(), sink.StackSize);
    }

    private static void MergeDone(ItemStackMergeOperation op, MergeState? __state)
    {
        if (__state is null || op.MovedQuantity <= 0 || op.SinkSlot.Itemstack is not { } sink) return;
        PathogenMetadata.MixInto(sink, __state.SinkCount, __state.Incoming, op.MovedQuantity);
    }

    public void Dispose()
    {
        if (--owners == 0) Harmony.UnpatchAll(PatchId);
    }
}
