using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Seraph.Core.Framework;

namespace Seraph.Server;

/// <summary>
/// Connects wildlife feeding to the two carcass implementations used by the
/// pack. Vanilla keeps a dead animal as an entity with a normalized harvest
/// weight. Butchering keeps the same weight on its ground-storable corpse item.
/// Both paths are changed in place so decay, temperature and harvest metadata
/// continue to belong to the original corpse.
/// </summary>
internal sealed partial class ScentCoordinator
{
    private const float CarcassMinimumWeight = .05f;
    private const float CarcassBiteWeight = .12f;
    private const string CarcassConsumedKey = "vsslssmodCarcassConsumed";
    private const string CarcassRemainingKey = "vsslssmodCarcassRemaining";

    internal static float CarcassWeightAfterBite(float weight, out bool exhausted)
    {
        weight = float.IsFinite(weight) ? Math.Clamp(weight, 0, 1) : 1;
        var after = Math.Max(0, weight - Math.Clamp(CarcassBiteWeight, .01f, .5f));
        exhausted = after <= CarcassMinimumWeight;
        return exhausted ? CarcassMinimumWeight : after;
    }

    internal static bool IsCarcassStack(ItemStack? stack)
        => stack is { StackSize: > 0 } && TryClassify(stack, out var kind) && kind == ScentKind.Carcass
            && !stack.Attributes.GetBool(CarcassConsumedKey);

    private bool TryConsumeCarcassBody(EntityAgent animal, Source source, Mind mind, double seconds)
    {
        if (source.Kind != SourceKind.Carcass) return false;
        var body = tracked.Values.OfType<EntityAgent>()
            .Where(entity => !entity.Alive && !entity.WatchedAttributes.GetBool(CarcassConsumedKey)
                && entity.Pos.Dimension == source.Dimension
                && (entity.Pos.X - source.X) * (entity.Pos.X - source.X)
                    + (entity.Pos.Y - source.Y) * (entity.Pos.Y - source.Y)
                    + (entity.Pos.Z - source.Z) * (entity.Pos.Z - source.Z) <= 4
                && entity.Pos.SquareDistanceTo(animal.Pos) <= 16)
            .OrderBy(entity => entity.Pos.SquareDistanceTo(animal.Pos))
            .FirstOrDefault();
        var harvest = body?.GetBehavior<EntityBehaviorHarvestable>();
        if (body is null || harvest is null || harvest.IsHarvested) return false;
        if (!portions.Add(source))
        {
            mind.State = "Contested";
            mind.NextBite = seconds + 2 - mind.Courage;
            return true;
        }

        var before = harvest.AnimalWeight;
        var after = CarcassWeightAfterBite(before, out var exhausted);
        harvest.AnimalWeight = after;
        // A dead entity still owns the native seasonal weight clock. Freeze it
        // after the first wildlife bite so the consumed mass cannot regrow while
        // the corpse is waiting for a player or for dead-decay.
        harvest.LastWeightUpdateTotalHours = double.MaxValue;
        body.WatchedAttributes.MarkPathDirty("animalWeight");
        if (exhausted)
        {
            body.WatchedAttributes.SetBool(CarcassConsumedKey, true);
            body.WatchedAttributes.MarkPathDirty(CarcassConsumedKey);
            // DecayNow creates the configured vanilla carcass block and leaves
            // the native despawn/harvest lifecycle intact.
            body.GetBehavior<EntityBehaviorDeadDecay>()?.DecayNow();
        }

        var mass = Math.Max(.5, (body.Properties?.Weight ?? 50) * .02 * Math.Max(before, CarcassMinimumWeight));
        EatPortion(animal, api.World.Calendar.TotalHours, PortionFill(animal.Properties?.Weight ?? 0, mass));
        mind.Appetite = Appetite(animal, api.World.Calendar.TotalHours);
        mind.Investigated = null;
        mind.InvestigationUntil = 0;
        PoseMeal(animal, mind, source, seconds);
        return true;
    }

    private bool TryConsumeCarcassItem(EntityAgent animal, Source source, Mind mind, double seconds)
    {
        if (source.Kind != SourceKind.GroundCarcass) return false;
        ItemStack? stack = null;
        Action<ItemStack>? replace = null;
        Action? dirty = null;
        if (source.ItemId != 0)
        {
            if (api.World.GetEntityById(source.ItemId) is not EntityItem { Alive: true, OnGround: true } item
                || item.Pos.Dimension != animal.Pos.Dimension || item.Pos.SquareDistanceTo(animal.Pos) > 4) return false;
            stack = item.Itemstack;
            replace = value =>
            {
                item.Itemstack = value;
                item.WatchedAttributes.MarkPathDirty("itemstack");
            };
            dirty = () => { };
        }
        else if (source.Slot >= 0)
        {
            var pos = new BlockPos((int)Math.Floor(source.X), (int)Math.Floor(source.Y),
                (int)Math.Floor(source.Z), source.Dimension);
            if (api.World.Claims.Get(pos)?.Length > 0
                || api.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityGroundStorage storage
                || source.Slot >= storage.Inventory.Count || source.DistanceSquared(animal.Pos) > 4) return false;
            var slot = storage.Inventory[source.Slot];
            stack = slot.Itemstack;
            replace = value => slot.Itemstack = value;
            dirty = () => { slot.MarkDirty(); storage.MarkDirty(true); };
        }
        if (!IsCarcassStack(stack) || replace is null || dirty is null) return false;
        if (!portions.Add(source))
        {
            mind.State = "Contested";
            mind.NextBite = seconds + 2 - mind.Courage;
            return true;
        }

        var before = stack!.Attributes.GetFloat(CarcassRemainingKey,
            stack.Attributes.GetFloat("animalWeight", 1));
        var after = CarcassWeightAfterBite(before, out var exhausted);
        stack.Attributes.SetFloat(CarcassRemainingKey, after);
        stack.Attributes.SetFloat("animalWeight", after);
        ItemStack result = stack;
        if (exhausted)
        {
            stack.Attributes.SetBool(CarcassConsumedKey, true);
            result = MakeCarcassRemains(stack) ?? stack;
        }
        replace(result);
        dirty();

        var mass = Math.Max(.5, 2 * Math.Max(before, CarcassMinimumWeight));
        EatPortion(animal, api.World.Calendar.TotalHours, PortionFill(animal.Properties?.Weight ?? 0, mass));
        mind.Appetite = Appetite(animal, api.World.Calendar.TotalHours);
        mind.Investigated = null;
        mind.InvestigationUntil = 0;
        PoseMeal(animal, mind, source, seconds);
        return true;
    }

    private ItemStack? MakeCarcassRemains(ItemStack source)
    {
        var bone = api.World.GetItem(new AssetLocation("butchering:strongbone"))
            ?? api.World.GetItem(new AssetLocation("game:bone"));
        if (bone is null) return null;
        var remains = new ItemStack(bone, 1);
        remains.Attributes.SetString("vsslssmodCarcassSource", source.Collectible.Code.ToString());
        return remains;
    }
}
