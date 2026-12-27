using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Seraph.Core.Framework;

namespace Seraph.Server;

/// <summary>
/// Vanilla stores harvest weight on an entity and Butchering on a ground-storable
/// item. Dead keeps its player corpse alive until its own decay handler drops
/// inventory and places the skeleton.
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
        if (source.Kind == SourceKind.PlayerCorpse)
        {
            if (source.ItemId == 0 || tracked.GetValueOrDefault(source.ItemId) is not EntityAgent corpseBody
                || !DeadPlayerCorpse(corpseBody) || !AvailableCorpse(corpseBody) || !Contact(animal, corpseBody, false)) return false;
            if (!portions.Add(source with { Range = 0 }))
            {
                mind.State = "Contested";
                mind.NextBite = seconds + 2 - mind.Courage;
                return true;
            }

            var corpseBefore = corpseBody.WatchedAttributes.GetFloat(CarcassRemainingKey, 1);
            if (!float.IsFinite(corpseBefore) || corpseBefore <= 0) return false;
            var corpseAfter = CarcassWeightAfterBite(corpseBefore, out var corpseExhausted);
            if (corpseExhausted)
            {
                var expiry = corpseBody.GetBehavior("deadexpire");
                var decay = expiry?.GetType().GetMethod("Decay", BindingFlags.Instance | BindingFlags.Public,
                    null, [typeof(bool)], null);
                if (decay is null) return false;
                corpseBody.WatchedAttributes.SetFloat(CarcassRemainingKey, CarcassMinimumWeight);
                corpseBody.WatchedAttributes.SetBool(CarcassConsumedKey, true);
                try { decay.Invoke(expiry, [false]); }
                catch (Exception ex)
                {
                    corpseBody.WatchedAttributes.SetFloat(CarcassRemainingKey, corpseBefore);
                    corpseBody.WatchedAttributes.SetBool(CarcassConsumedKey, false);
                    WarnSource(ex);
                    return false;
                }
                corpseBody.WatchedAttributes.MarkPathDirty(CarcassConsumedKey);
            }
            else
            {
                corpseBody.WatchedAttributes.SetFloat(CarcassRemainingKey, corpseAfter);
                corpseBody.WatchedAttributes.MarkPathDirty(CarcassRemainingKey);
            }

            var corpseMass = Math.Max(.5, (corpseBody.Properties?.Weight ?? 75) * .02 * Math.Max(corpseBefore, CarcassMinimumWeight));
            EatPortion(animal, api.World.Calendar.TotalHours, PortionFill(animal.Properties?.Weight ?? 0, corpseMass));
            mind.Appetite = Appetite(animal, api.World.Calendar.TotalHours);
            mind.Investigated = null;
            mind.InvestigationUntil = 0;
            PoseMeal(animal, mind, source, seconds);
            return true;
        }
        if (source.Kind != SourceKind.Carcass) return false;
        if (source.ItemId == 0 || tracked.GetValueOrDefault(source.ItemId) is not EntityAgent { Alive: false } body
            || !AvailableCorpse(body) || !Contact(animal, body, false)) return false;
        var harvest = body.GetBehavior<EntityBehaviorHarvestable>();
        if (harvest is null || harvest.IsHarvested) return false;
        if (!portions.Add(source with { Range = 0 }))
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
                || !AvailableCorpse(item) || !Contact(animal, item, false)) return false;
            stack = item.Itemstack;
            replace = value =>
            {
                item.Itemstack = value;
            };
            dirty = () => item.WatchedAttributes.MarkPathDirty("itemstack");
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
        if (!IsCarcassStack(stack) || stack!.StackSize != 1 || replace is null || dirty is null) return false;
        if (!portions.Add(source with { Range = 0 }))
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
