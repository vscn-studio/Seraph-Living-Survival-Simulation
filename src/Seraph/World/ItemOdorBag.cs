using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Seraph.World;

public sealed class ItemOdorBag : Item
{
    private const string Expires = "vsslssmodAbsorberExpires";

    private static readonly string[] MergeIgnored = [.. GlobalConstants.IgnoredStackAttributes, Expires];

    internal static bool Spent(ItemStack stack, IGameCalendar? calendar)
        => calendar != null && stack.Attributes.TryGetDouble(Expires) is double end
            && double.IsFinite(end) && end <= calendar.TotalHours;

    public override int GetMergableQuantity(ItemStack sinkStack, ItemStack sourceStack, EnumMergePriority priority)
    {
        if (sinkStack.Collectible != this || sourceStack.Collectible != this || sinkStack == sourceStack
            || !Equals(sinkStack, sourceStack, MergeIgnored)) return 0;
        return Math.Clamp(MaxStackSize - sinkStack.StackSize, 0, Math.Max(0, sourceStack.StackSize));
    }

    public override void TryMergeStacks(ItemStackMergeOperation op)
    {
        var sink = op.SinkSlot.Itemstack;
        var source = op.SourceSlot.Itemstack;
        if (sink == null || source == null) return;
        var oldCount = sink.StackSize;
        var a = sink.Attributes.TryGetDouble(Expires);
        var b = source.Attributes.TryGetDouble(Expires);
        // Unopened bags retain their first-use timer when combined with one another.
        if (a == null && b == null) { base.TryMergeStacks(op); return; }
        if (op.World?.Calendar is not { } calendar) return;
        var now = calendar.TotalHours;
        var month = calendar.DaysPerMonth * calendar.HoursPerDay;
        if (month <= 0 || !double.IsFinite(now + month)) return;
        double Remaining(double? end) => end == null ? month : double.IsFinite(end.Value) ? Math.Max(0, end.Value - now) : 0;
        base.TryMergeStacks(op);
        var moved = sink.StackSize - oldCount;
        if (moved <= 0) return;
        // Use only transferred units. A partial source stack keeps its original timer.
        var total = Remaining(a) * oldCount + Remaining(b) * moved;
        sink.Attributes.SetDouble(Expires, now + total / sink.StackSize);
    }

    internal static bool CheckIngredients(IPlayer player, IRecipeBase recipe, ItemSlot[] ingredients)
    {
        if (recipe is not GridRecipe grid || grid.Output?.ResolvedItemStack?.Collectible is not ItemOdorBag) return true;
        foreach (var slot in ingredients)
        {
            if (slot?.Itemstack is not { } stack) continue;
            if (stack.Collectible is ItemOdorBag && !Spent(stack, player?.Entity?.World?.Calendar)) return false;
            if (stack.Collectible.GetCollectibleInterface<IHeldBag>() is { } bag && !bag.IsEmpty(stack)) return false;
        }
        return true;
    }

    internal static bool Active(ItemStack? stack, IGameCalendar calendar, ItemSlot? owner)
    {
        if (stack?.Collectible is not ItemOdorBag || stack.StackSize <= 0) return false;
        var now = calendar.TotalHours;
        if (!stack.Attributes.HasAttribute(Expires))
        {
            var duration = calendar.DaysPerMonth * calendar.HoursPerDay;
            if (duration <= 0 || !double.IsFinite(now + duration)) return false;
            stack.Attributes.SetDouble(Expires, now + duration);
            owner?.MarkDirty();
        }
        return stack.Attributes.GetDouble(Expires) > now;
    }

    public override void GetHeldItemInfo(ItemSlot slot, StringBuilder text, IWorldAccessor world, bool debug)
    {
        base.GetHeldItemInfo(slot, text, world, debug);
        text.AppendLine(Lang.Get("vsslssmod:absorber-help"));
        if (slot.Itemstack is not { } stack || world.Calendar is not { HoursPerDay: > 0 } calendar) return;
        var end = stack.Attributes.TryGetDouble(Expires);
        var days = end.HasValue ? (end.Value - calendar.TotalHours) / calendar.HoursPerDay : calendar.DaysPerMonth;
        if (days <= 0) text.AppendLine(Lang.Get("vsslssmod:absorber-spent"));
        else if (stack.StackSize > 1)
            text.AppendLine(Lang.Get("vsslssmod:absorber-stack", days.ToString("0.##"), (days * stack.StackSize).ToString("0.##")));
        else if (end.HasValue) text.AppendLine(Lang.Get("vsslssmod:absorber-left", days.ToString("0.##")));
    }
}
