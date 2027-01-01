using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Seraph.World;

// Logging Expanded stores real log stacks inside the trunk's one-slot inventory.
// The visual size class on the block is not the quantity of timber.
internal static class LoggingTrunks
{
    internal static bool IsTrunk(ItemStack? stack) => stack?.Block?.Code is { Domain: "loggingmod" } code
        && code.Path.StartsWith("treetrunk-", StringComparison.Ordinal);

    internal static bool IsLog(ItemStack? stack) => stack?.Block?.FirstCodePart() is "log" or "logsection" or "debarkedlog";

    internal static int Branches(ItemStack trunk) => Math.Max(0, trunk.Attributes.GetInt("branchCount"));

    internal static ItemStack? Logs(ItemStack trunk) => trunk.Attributes.GetTreeAttribute("slots")?.GetItemstack("0");

    internal static bool HasTimber(ItemStack? stack) => IsTrunk(stack) && Logs(stack!) is { StackSize: > 0 };

    internal static ItemSlot? CarriedTrunk(IPlayer player)
    {
        foreach (var inventoryName in new[] { "backpack", "hotbar" })
        {
            var inventory = player.InventoryManager.GetOwnInventory(inventoryName);
            if (inventory == null) continue;
            foreach (var slot in inventory)
                if (HasTimber(slot.Itemstack)) return slot;
        }
        return null;
    }

    internal static ItemStack? Unbranched(IWorldAccessor world, ItemStack trunk, int removed)
    {
        var left = Branches(trunk) - removed;
        var variant = world.GetBlock(trunk.Block.CodeWithVariant("branches", left > 0 ? "yes" : "no"));
        if (variant is null || variant.IsMissing || variant.Id == 0) return null;
        var result = new ItemStack(variant) { Attributes = trunk.Attributes.Clone() };
        result.Attributes.SetInt("branchCount", left);
        return result;
    }

    internal static bool Cut(IWorldAccessor world, ItemStack trunk, out ItemStack? remainder, out ItemStack? product)
    {
        remainder = product = null;
        if (Branches(trunk) > 0 || Logs(trunk) is not { StackSize: > 0 } logs) return false;
        if (!logs.ResolveBlockOrItem(world) || !IsLog(logs) || logs.Block.IsMissing) return false;
        var log = logs.Block;
        if (log.Code.Path.StartsWith("log-grown-", StringComparison.Ordinal))
            log = world.GetBlock(new AssetLocation(log.Code.Domain, "log-placed-" + log.Code.Path[10..]));
        if (log == null || log.IsMissing || log.Id == 0) return false;
        if (logs.StackSize > 1)
        {
            var left = logs.StackSize - 1;
            var size = left switch { <= 4 => "xs", <= 8 => "sm", <= 15 => "md", <= 24 => "lg", <= 35 => "xl", _ => "xxl" };
            var variant = world.GetBlock(trunk.Block.CodeWithVariant("size", size));
            if (variant == null || variant.IsMissing || variant.Id == 0) return false;
            remainder = new ItemStack(variant) { Attributes = trunk.Attributes.Clone() };
            var attrs = remainder.Attributes;
            Logs(remainder)!.StackSize = left;
            // A partly cut trunk can be removed and returned to a resin rack.
            var fraction = (float)left / logs.StackSize;
            attrs.SetFloat("resinMaxMl", attrs.GetFloat("resinMaxMl") * fraction);
            attrs.SetFloat("resinDrainedMl", attrs.GetFloat("resinDrainedMl") * fraction);
            attrs.SetInt("resinLogCount", Math.Min(left, attrs.GetInt("resinLogCount")));
        }
        product = new ItemStack(log) { Attributes = logs.Attributes.Clone() };
        return true;
    }

    internal static ItemStack? PullFromRack(BlockEntity? storage)
    {
        if (storage == null || storage.GetType().FullName != "LoggingMod.BETrunkStorage") return null;
        var type = storage.GetType();
        if (type.GetProperty("IsEmpty")?.GetValue(storage) is not false) return null;
        if (type.GetMethod("PopTrunk", Type.EmptyTypes)?.Invoke(storage, null) is not ItemStack trunk) return null;
        storage.MarkDirty(true);
        return trunk;
    }

    internal static bool SameClaims(IWorldAccessor world, BlockPos a, BlockPos b)
        => world.Claims.Get(a)?.All(claim => claim.PositionInside(b)) != false
            && world.Claims.Get(b)?.All(claim => claim.PositionInside(a)) != false;
}
