using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Seraph.World;

public sealed class ItemOdorBag : Item
{
    private const string Expires = "vsslssmodAbsorberExpires";

    internal static bool CheckIngredients(IPlayer player, IRecipeBase recipe, ItemSlot[] ingredients)
    {
        if (recipe is not GridRecipe grid || grid.Output?.ResolvedItemStack?.Collectible is not ItemOdorBag) return true;
        foreach (var slot in ingredients)
            if (slot?.Itemstack is { } stack && stack.Collectible.GetCollectibleInterface<IHeldBag>() is { } bag
                && !bag.IsEmpty(stack)) return false;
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
        if (slot.Itemstack?.Attributes.TryGetDouble(Expires) is not double expiry || world.Calendar is not { } calendar) return;
        var days = (expiry - calendar.TotalHours) / calendar.HoursPerDay;
        text.AppendLine(days > 0 ? Lang.Get("vsslssmod:absorber-left", days.ToString("0.##")) : Lang.Get("vsslssmod:absorber-spent"));
    }
}
