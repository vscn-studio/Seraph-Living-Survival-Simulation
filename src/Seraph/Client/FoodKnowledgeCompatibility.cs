using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Seraph.Client;

/// <summary>Optional bridge to Foragers Gamble's per-player food discovery state.</summary>
internal static class FoodKnowledgeCompatibility
{
    private static readonly Lazy<System.Func<EntityAgent, ItemStack, bool>?> IsKnownDelegate = new(() =>
    {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("ForagersGamble.Knowledge", throwOnError: false))
            .FirstOrDefault(candidate => candidate is not null);
        var method = type?.GetMethod("IsKnown", BindingFlags.Public | BindingFlags.Static, null,
            [typeof(EntityAgent), typeof(ItemStack)], null);
        if (method is null || method.ReturnType != typeof(bool)) return null;
        try { return method.CreateDelegate<System.Func<EntityAgent, ItemStack, bool>>(); }
        catch { return null; }
    });

    internal static bool HasMod => IsKnownDelegate.Value is not null;

    internal static bool IsKnownToPlayer(EntityPlayer player, ItemStack stack)
    {
        var survival = player.Player?.WorldData?.CurrentGameMode == EnumGameMode.Survival;
        var fn = IsKnownDelegate.Value;
        bool? known = null;
        if (fn is not null)
        {
            try { known = fn(player, stack); }
            catch { }
        }
        return ShouldList(survival, known);
    }

    internal static bool IsKnownToPlayer(EntityPlayer player, ItemStack stack, Dictionary<CollectibleObject, bool> memo)
    {
        if (stack.Collectible is not null
            && (stack.Attributes.Count == 0 || stack.Block is Vintagestory.GameContent.BlockPie))
        {
            if (memo.TryGetValue(stack.Collectible, out var cached)) return cached;
            var result = IsKnownToPlayer(player, stack);
            memo[stack.Collectible] = result;
            return result;
        }
        return IsKnownToPlayer(player, stack);
    }

    internal static bool ShouldList(bool survival, bool? known) => !survival || known is not false;
}
