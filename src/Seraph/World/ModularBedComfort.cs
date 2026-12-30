using Seraph.Core.Simulation;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.World;

// Modular Beds 0.7 encodes the mattress, cover and pillow in each lane's
// block state. Only the topper is stored separately on the bed entity.
internal static class ModularBedComfort
{
    internal static bool IsModular(Block? bed) => bed is BlockBed && bed.Code?.Domain == "modularbeds";

    internal static BlockEntityBed? Seat(Block bed, IWorldAccessor world, BlockPos pos)
    {
        // Moving straight back from the feet preserves the clicked lane on a double bed.
        if (bed.Variant.TryGetValue("part", out var part) && part == "feet")
        {
            if (!bed.Variant.TryGetValue("side", out var side) || BlockFacing.FromCode(side) is not { } direction) return null;
            pos = pos.AddCopy(direction.Opposite);
        }
        return world.BlockAccessor.GetBlockEntity(pos) as BlockEntityBed;
    }

    internal static SleepSurface? Resolve(Block bed, BlockEntityBed? seat, ItemStack? held)
    {
        // The native efficiency is a duration. Dividing by 0.8 like an ordinary
        // bed would cap spring beds even before fitting any bedding.
        var family = bed.Code.Path.AsSpan();
        var separator = family.IndexOf('-');
        if (separator <= 0) return null;
        family = family[..separator];
        if (!bed.Variant.TryGetValue("state", out var state) && !bed.Variant.TryGetValue("material", out state))
            return null;
        if (family is "doublemattress" or "springroll" or "featherroll")
            return state switch {
                "hay" => new(.63, .25, .35), "feather" => new(.76, .45, .15), "spring" => new(.84, .15, .55), _ => null
            };
        var frame = family switch
        {
            "bed" or "doublebed" => 0,
            "slattedbed" or "doubleslattedbed" => 1,
            "sturdybed" or "doublesturdybed" => 2,
            _ => -1
        };
        if (frame < 0) return null;
        if (state is "unassembled" or "nailed" or "bare") return new SleepSurface(0);
        var bedding = state.AsSpan();
        var split = state.IndexOf("pillow", StringComparison.Ordinal);
        var pillow = 0;
        var pillowClo = 0d;
        if (split >= 0)
        {
            (pillow, pillowClo) = bedding[(split + 6)..] switch
            {
                "hay" => (1, .01), "feather" => (2, .03),
                "hide" or "bearblack" or "bearbrown" or "bearpolar" or "bearpanda" => (2, .05),
                _ => (0, 0d)
            };
            bedding = bedding[..split];
        }
        var cover = 0;
        if (bedding.EndsWith("furcover", StringComparison.Ordinal)) { cover = 4; bedding = bedding[..^8]; }
        else if (bedding.EndsWith("testcover", StringComparison.Ordinal)) { cover = 3; bedding = bedding[..^9]; }
        else if (bedding.EndsWith("cover", StringComparison.Ordinal)) { cover = 3; bedding = bedding[..^5]; }
        var (mattress, insulation, air) = bedding switch {
            "grass" or "hay" => (74, .25, .35), "feather" => (83, .45, .15), "spring" => (88, .15, .55), _ => (0, 0d, 0d)
        };
        if (mattress == 0) return null;
        var topper = held is null ? InstalledTopper(seat)
            : held.Attributes.GetTreeAttribute("types")?.GetString("topper") switch
            {
                "linen" => 4, "pelt" => family.StartsWith("double", StringComparison.Ordinal) ? 3 : 2, _ => 0
            };
        // Whole-body equivalent insulation, not the uncompressed thickness of the fabric.
        insulation += pillowClo + (frame == 1 ? 0 : .08);
        if (frame == 1) air += .2;
        switch (topper)
        {
            case 2: insulation += .28; air -= .15; break;
            case 3: insulation += .38; air -= .2; break;
            case 4: insulation += .15; air += .25; break;
        }
        var coverage = 0d;
        if (cover > 0)
        {
            var style = cover == 4 ? "fur" : held is null ? BlanketStyle(seat)
                : held.Attributes.GetTreeAttribute("types")?.GetString("blanket");
            var (warmth, permeability, protection) = style switch {
                "fur" => (.95, .15, .75), "hide" => (.75, .2, .65),
                "wool" => (.70, .45, .6), _ => (.45, .65, .45)
            };
            insulation += warmth;
            air *= permeability;
            coverage = protection;
        }
        return new((mattress + frame + cover + pillow + topper) / 100d,
            insulation, Math.Clamp(air, 0, 1), coverage);
    }

    // The blanket item only exists on the left of a double bed. The rendering
    // library synchronizes its material on every part, including the right seat.
    private static string? BlanketStyle(BlockEntityBed? seat)
    {
        if (seat?.Behaviors is not { } behaviors) return null;
        foreach (var behavior in behaviors)
        {
            var type = behavior.GetType();
            if (type.FullName != "AttributeRenderingLibrary.BlockEntityBehaviorShapeTexturesFromAttributes") continue;
            var variants = type.GetProperty("Variants")?.GetValue(behavior);
            return variants?.GetType().GetMethod("Get", [typeof(string)])?.Invoke(variants, ["blanket"]) as string;
        }
        return null;
    }

    private static int InstalledTopper(BlockEntityBed? seat)
    {
        // Read public members without linking or instantiating the optional mod.
        // No serialization, inventory changes or edits to shared block attributes.
        var type = seat?.GetType();
        var stack = type?.FullName switch
        {
            "ModularBeds.BlockEntityModularBed" => type.GetProperty("TopperStack")?.GetValue(seat) as ItemStack,
            "ModularBeds.DoubleSeat" => type.GetField("Topper")?.GetValue(seat) as ItemStack,
            _ => null
        };
        return stack?.Collectible?.Code switch
        {
            { Domain: "modularbeds", Path: "linentopper-single" or "linentopper-double" } => 4,
            { Domain: "game", Path: "hide-pelt-huge" } => 3,
            { Domain: "game", Path: "hide-pelt-large" } => 2,
            _ => 0
        };
    }
}
