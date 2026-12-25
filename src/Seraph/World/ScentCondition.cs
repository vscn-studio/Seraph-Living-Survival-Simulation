using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace Seraph.World;

internal static class ScentCondition
{
    // Read the engine's existing perish clock without ticking or cloning the stack.
    internal static double Decay(ItemStack stack)
    {
        var state = stack.Attributes.GetTreeAttribute("transitionstate");
        if (state?["transitionedHours"] is FloatArrayAttribute elapsed
            && state["freshHours"] is FloatArrayAttribute fresh && state["transitionHours"] is FloatArrayAttribute duration
            && stack.Collectible.TransitionableProps is { } props)
        {
            for (var i = 0; i < props.Length && i < fresh.value.Length && i < elapsed.value.Length && i < duration.value.Length; i++)
                if (props[i].Type == EnumTransitionType.Perish && duration.value[i] > 0)
                    return Math.Clamp((elapsed.value[i] - fresh.value[i]) / duration.value[i], 0, 1);
        }
        return Math.Clamp(1 - stack.Attributes.GetDecimal("freshness", 1), 0, 1);
    }
}
