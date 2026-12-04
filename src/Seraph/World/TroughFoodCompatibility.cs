using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.World;

internal static class TroughFoodCompatibility
{
    internal static void Patch(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(ItemSlotTrough), nameof(ItemSlotTrough.getContentConfig)),
            transpiler: new HarmonyMethod(typeof(TroughFoodCompatibility), nameof(FeedTemplateComparison)));
        foreach (var method in RecipeMetadataCompatibility.MethodsComparingStacks(typeof(BlockTroughBase)))
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(TroughFoodCompatibility), nameof(HelpComparison)));
        var fill = new HarmonyMethod(typeof(TroughFoodCompatibility), nameof(FillComparisons));
        harmony.Patch(AccessTools.Method(typeof(BlockEntityTrough), "OnInteract"), transpiler: fill);
        harmony.Patch(AccessTools.Method(typeof(ItemSlotTrough), nameof(ItemSlotTrough.troughable)), transpiler: fill);
    }

    private static ItemStack ForTemplate(ItemStack input, ItemStack? template)
        => input.Id == template?.Id && input.Class == template.Class && !template.Attributes.HasAttribute(PathogenMetadata.Key)
            ? PathogenMetadata.WithoutLoad(input) : input;

    private static bool MatchesTemplate(ItemStack input, IWorldAccessor world, ItemStack? template, string[] ignored)
        => ForTemplate(input, template).Equals(world, template, ignored);

    // The help predicate calls Equals on the displayed template, with the stored feed as its argument.
    private static bool MatchesHelp(ItemStack template, IWorldAccessor world, ItemStack input, string[] ignored)
        => template.Equals(world, ForTemplate(input, template), ignored);

    private static bool SameFeed(ItemStack incoming, IWorldAccessor world, ItemStack stored, string[] ignored, BlockEntityTrough trough)
    {
        if (incoming.Equals(world, stored, ignored)) return true;
        if (incoming.Id != stored.Id || incoming.Class != stored.Class ||
            !PathogenMetadata.WithoutLoad(incoming).Equals(world, PathogenMetadata.WithoutLoad(stored), ignored)) return false;

        // A modded trough may list distinct feeds with explicitly required attributes on the same item.
        var rules = trough.contentConfigs;
        var feed = ItemSlotTrough.getContentConfig(world, rules, new DummySlot(incoming));
        return feed is not null && feed == ItemSlotTrough.getContentConfig(world, rules, new DummySlot(stored));
    }

    private static ItemStack? TakeFeed(ItemSlot source, int quantity, BlockEntityTrough trough)
    {
        var portion = source.TakeOut(quantity);
        // OnInteract stores the first portion intact. Subsequent fills increment StackSize directly.
        if (portion is null) return null;
        if (trough.Inventory[0].Itemstack is { } stored) PathogenMetadata.MixInto(stored, stored.StackSize, portion, portion.StackSize);
        else PathogenMetadata.ClearLegacyEmpty(portion);
        return portion;
    }

    private static IEnumerable<CodeInstruction> FeedTemplateComparison(IEnumerable<CodeInstruction> instructions)
        => Transpilers.MethodReplacer(instructions, RecipeMetadataCompatibility.StackEquals,
            AccessTools.Method(typeof(TroughFoodCompatibility), nameof(MatchesTemplate)));

    private static IEnumerable<CodeInstruction> HelpComparison(IEnumerable<CodeInstruction> instructions)
        => Transpilers.MethodReplacer(instructions, RecipeMetadataCompatibility.StackEquals,
            AccessTools.Method(typeof(TroughFoodCompatibility), nameof(MatchesHelp)));

    private static IEnumerable<CodeInstruction> FillComparisons(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var isSlot = original.DeclaringType == typeof(ItemSlotTrough);
        var takeOut = AccessTools.Method(typeof(ItemSlot), nameof(ItemSlot.TakeOut), [typeof(int)]);
        foreach (var instruction in instructions)
        {
            var compare = instruction.Calls(RecipeMetadataCompatibility.StackEquals);
            if (compare || instruction.Calls(takeOut))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                if (isSlot) yield return CodeInstruction.LoadField(typeof(ItemSlotTrough), "be");
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(TroughFoodCompatibility), compare ? nameof(SameFeed) : nameof(TakeFeed));
            }
            yield return instruction;
        }
    }
}
