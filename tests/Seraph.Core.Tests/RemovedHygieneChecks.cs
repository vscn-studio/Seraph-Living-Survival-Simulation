using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Seraph.Core.Framework;

internal static class RemovedHygieneChecks
{
    internal static void LegacyState()
    {
        var original = FrameworkState.Create("removed-hygiene") with { Dirtiness = .35 };
        var json = JsonNode.Parse(JsonSerializer.Serialize(original))!;
        json["HandPathogens"] = JsonNode.Parse("""{"shigella":0.8}""");
        var restored = JsonSerializer.Deserialize<FrameworkState>(json.ToJsonString(), new JsonSerializerOptions {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })!;
        if (restored.Validate() is not null || restored.Dirtiness != original.Dirtiness
            || JsonSerializer.Serialize(restored).Contains("HandPathogens", StringComparison.Ordinal))
            throw new Exception("Obsolete hand burden must be discarded without rejecting the save or altering body dirt.");
    }
}
