using System.Text.Json;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace Seraph.World;

/// <summary>Concentration per item, retained by native item cloning/splitting and equality checks.</summary>
internal static class PathogenMetadata
{
    internal const string Key = "vsslssmod:pathogens-v1";
    private static IReadOnlyDictionary<string, double>? Parse(IAttribute? attribute)
    {
        if (attribute is null) return PathogenLoads.Empty;
        if (attribute is not StringAttribute { value: { } json } || json.Length > 4096) return null;
        if (json == "{}") return PathogenLoads.Empty;
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, double>>(json);
            return PathogenLoads.Valid(values) ? values : null;
        }
        catch (JsonException) { return null; }
    }
    internal static IReadOnlyDictionary<string, double> Read(ItemStack stack)
        => Parse(stack.Attributes[Key]) ?? PathogenLoads.Empty;

    // Inventories, dropped items and stacks nested in containers share this deserialization path.
    internal static void ClearLegacyEmpty(ItemStack __instance)
    {
        if (__instance.Attributes[Key] is { } stored && Parse(stored) is { } values && !values.Values.Any(v => v > 0))
            __instance.Attributes.RemoveAttribute(Key);
    }

    internal static void Write(ItemStack stack, IReadOnlyDictionary<string, double> values)
    {
        if (!PathogenLoads.Valid(values)) throw new ArgumentException("Invalid surface pathogen metadata.");
        if (values.Values.Any(v => v > 0))
            stack.Attributes.SetString(Key, JsonSerializer.Serialize(values.OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value)));
        else
            stack.Attributes.RemoveAttribute(Key);
    }

    // Strip only the outer stack's recognized record. Nested contents and foreign attributes still participate in equality.
    internal static ItemStack WithoutLoad(ItemStack stack)
    {
        if (stack.Attributes[Key] is not { } stored || Parse(stored) is null) return stack;
        var copy = stack.Clone();
        copy.Attributes.RemoveAttribute(Key);
        return copy;
    }

    internal static void MixInto(ItemStack sink, int oldCount, ItemStack incoming, int moved)
    {
        if (sink.Attributes[Key] is null && incoming.Attributes[Key] is null) return;
        if (Parse(sink.Attributes[Key]) is { } existing && Parse(incoming.Attributes[Key]) is { } added)
            Write(sink, PathogenLoads.Mix(existing, oldCount, added, moved));
    }
    internal static IReadOnlyDictionary<string, double> Shed(FrameworkState state)
        => state.Diseases.Where(d => Pathogens.Fecal(d.Pathogen) && d.Phase is DiseasePhase.Symptomatic or DiseasePhase.Recovering)
            .ToDictionary(d => d.Pathogen, d => Math.Clamp(d.Burden, .1, 1));
}
