using Seraph.Application;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace Seraph.World;

/// <summary>Read both batches before a container changes either stack. Mix only the units accepted.</summary>
internal sealed class WaterTransfer
{
    private readonly IWorldAccessor world;
    private readonly ItemStack template;
    private readonly WaterBatch? existing;
    private readonly WaterBatch incoming;
    private readonly double units;
    private readonly int available;
    internal int BeforeCount { get; }

    private WaterTransfer(IWorldAccessor world, ItemStack? stored, ItemStack source, WaterBatch? existing,
        WaterBatch incoming, double units, int available)
    {
        this.world = world;
        template = stored ?? source;
        this.existing = existing;
        this.incoming = incoming;
        this.units = units;
        this.available = available;
        BeforeCount = stored?.StackSize ?? 0;
    }

    private static bool IsNativeWater(ItemStack stack)
        => stack.Collectible.Code.Domain == "game" && stack.Collectible.Code.Path is "waterportion" or "saltwaterportion";

    private static ItemStack ComparableWater(ItemStack stack, CollectibleObject identity)
    {
        var copy = new ItemStack(identity) { Attributes = stack.Attributes.Clone() };
        copy.Attributes.RemoveAttribute(WaterMetadata.Key);
        copy.Attributes.RemoveAttribute(WaterMetadata.TemperatureUpdatedAtKey);
        copy.Attributes.RemoveAttribute("temperature");
        copy.Attributes.RemoveAttribute(NativeWaterHeating.RemainderKey);
        return copy;
    }

    // Only native fresh/salt water may change code. Preserve all unrelated addon attributes.
    internal static bool Matches(ItemStack stored, ItemStack source, bool allowBrine = true)
    {
        if (stored.Collectible != source.Collectible && !(allowBrine && IsNativeWater(stored) && IsNativeWater(source))) return false;
        var item = source.Collectible;
        return item.Equals(ComparableWater(stored, item), ComparableWater(source, item), GlobalConstants.IgnoredStackAttributes);
    }

    internal static double Units(ItemStack source)
    {
        var props = BlockLiquidContainerBase.GetContainableProps(source);
        return props is { Containable: true, ItemsPerLitre: > 0 } && float.IsFinite(props.ItemsPerLitre)
            ? props.ItemsPerLitre : 0;
    }

    internal static WaterTransfer? Prepare(IWorldAccessor world, SeraphServerConfig config, ItemStack? stored,
        ItemStack source, double ambient, WaterBatch? supply = null, bool rain = false)
    {
        if (!WaterQuality.IsWater(source) || source.StackSize <= 0 || ReferenceEquals(stored, source)) return null;
        var units = Units(source);
        if (units == 0 || source.Collectible.GetTransitionableProperties(world, source, null) is { Length: > 0 }) return null;
        if (stored is not null && (!WaterQuality.IsWater(stored) || stored.StackSize <= 0 || Units(stored) != units
            || stored.Collectible.GetTransitionableProperties(world, stored, null) is { Length: > 0 }
            || !(rain ? IsNativeWater(stored) && IsNativeWater(source) : Matches(stored, source)))) return null;
        try
        {
            var incoming = supply is not null && !WaterMetadata.HasTag(source)
                ? supply : WaterQuality.ReadLiquidAt(world, source, ambient, config);
            var existing = stored is null ? null : WaterQuality.ReadLiquidAt(world, stored, ambient, config);
            if (incoming is null || incoming.Validate() is not null
                || stored is not null && (existing is null || existing.Validate() is not null)) return null;
            // Collected rain is measured by the receiver. There is no upstream stack to debit.
            return new(world, stored, source, existing, incoming, units, rain ? int.MaxValue : source.StackSize);
        }
        catch (InvalidDataException) { return null; }
    }

    internal ItemStack? Result(int added)
    {
        if (added <= 0 || added > available || added > int.MaxValue - BeforeCount
            || (BeforeCount + added) / units > WaterBatch.MaximumVolumeL) return null;
        var portion = incoming with { VolumeL = added / units };
        var batch = existing?.Mix(portion) ?? portion;
        var item = template.Collectible;
        if (IsNativeWater(template))
        {
            item = world.GetItem(new AssetLocation(batch.SaltGramsPerL > 5 ? "game:saltwaterportion" : "game:waterportion"));
            if (item is null || Units(new ItemStack(item)) != units) return null;
        }
        var result = new ItemStack(item, BeforeCount + added) { Attributes = template.Attributes.Clone() };
        // Fractional evaporation belongs to the previous heating operation.
        result.Attributes.RemoveAttribute(NativeWaterHeating.RemainderKey);
        WaterMetadata.WriteAt(world, result, batch);
        return result;
    }

    // Units are integer item counts throughout. Only litre-based callers round at the boundary.
    internal static ItemStack? Pour(IWorldAccessor world, SeraphServerConfig config, ItemStack? stored, ItemStack source,
        int requested, int capacity, double ambient, out int moved, WaterBatch? supply = null)
    {
        moved = 0;
        var count = stored?.StackSize ?? 0;
        if (count < 0 || count >= capacity || requested <= 0) return null;
        var amount = Math.Min(Math.Min(source.StackSize, requested), capacity - count);
        if (amount <= 0) return null;
        var result = Prepare(world, config, stored, source, ambient, supply)?.Result(amount);
        if (result is not null) moved = amount;
        return result;
    }
}
