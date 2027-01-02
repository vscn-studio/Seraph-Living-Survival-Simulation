using System.Text.Json.Nodes;
using JsonObject = Vintagestory.API.Datastructures.JsonObject;
using DataObject = System.Text.Json.Nodes.JsonObject;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;

namespace Seraph.Server;

/// <summary>Calibrate acquisition before entities and presses copy their resolved definitions.</summary>
internal static class FoodCalibration
{
    internal static void Apply(ICoreAPI api)
    {
        var catalog = System.Text.Json.JsonSerializer.Deserialize<FoodCatalog>(
            api.Assets.Get(new AssetLocation("vsslssmod:config/foods.json")).ToText())!;
        var animals = 0;
        if (api.Side == EnumAppSide.Server)
            foreach (var entity in api.World.EntityTypes)
                if (CalibrateAnimal(entity, catalog)) animals++;
        var presses = 0;
        foreach (var item in api.World.Items)
        {
            if (item?.Code is null) continue;
            var code = item.Code.ToString();
            var oilMl = code switch
            {
                "game:grain-sunflower" => 20,
                "game:legume-peanut" or "game:vegetable-peanut" => 40,
                "game:legume-soybean" or "game:vegetable-soybean" => 10,
                _ => 0
            };
            if (oilMl > 0)
            {
                var seed = item.LastCodePart();
                var attributes = JsonNode.Parse(item.Attributes?.ToString() ?? "{}")!.AsObject();
                // The press tests for < 0.01 L using a double after reading a float.
                // Keep a single 10 mL charge above that cutoff.
                attributes["juiceableProperties"] = new DataObject {
                    ["litresPerItem"] = MathF.BitIncrement(oilMl / 1000f),
                    ["liquidStack"] = new DataObject { ["type"] = "item", ["code"] = "game:oilportion-" + seed },
                    ["pressedStack"] = new DataObject { ["type"] = "item", ["code"] = "vsslssmod:oilmash-" + seed },
                    ["returnStack"] = new DataObject { ["type"] = "item", ["code"] = "vsslssmod:oilcake", ["stacksize"] = 1000 / oilMl }
                };
                item.Attributes = JsonObject.FromJson(attributes.ToJsonString());
                presses++;
                continue;
            }
            if (item.Attributes?["juiceableProperties"].Exists != true) continue;
            double litres;
            if (code == "game:grain-flax"
                && item.Attributes["juiceableProperties"]["pressedStack"]["code"].AsString() == "cottageindustry:oilcake-flax"
                && item.Attributes["juiceableProperties"]["liquidStack"]["code"].AsString() == "game:oilportion-flax")
            {
                // Cottage Industry multiplies the mill yield by 1.1. A 50 g portion
                // holds 21.08 g fat, so 16.5 mL recovers about 71% after milling.
                litres = .015;
            }
            else
            {
                if (!code.StartsWith("game:fruit-", StringComparison.Ordinal) && code != "cottageindustry:motleyapple") continue;
                if (catalog.Find(new ItemStack(item)) is not { PortionG: > 0 } profile) continue;
                litres = profile.PortionG * .7 / 1000;
            }
            var copy = JsonNode.Parse(item.Attributes.ToString()!)!.AsObject();
            copy["juiceableProperties"]!["litresPerItem"] = litres;
            item.Attributes = JsonObject.FromJson(copy.ToJsonString());
            presses++;
        }
        api.Logger.Notification("[vsslssmod] Food calibration: {0} animal definitions, {1} press yields.", animals, presses);
    }

    internal static bool IsRawMeat(string code) =>
        code is "game:redmeat-raw" or "game:bushmeat-raw" or "game:poultry-raw" or "game:fish-raw";

    private static double MeatFraction(string animal, bool poultry) => animal switch
    {
        "chicken" => .30,
        "hare" or "pig" => .25,
        "sheep" or "goat" or "gazelle" or "deer" or "tameddeer" or "semitameddeer" => .20,
        "bear" => .15,
        "wolf" or "fox" or "hyena" or "raccoon" => .10,
        _ when poultry => .30,
        _ => .03 // Preserve the previous rate for fish and unlisted animals.
    };

    internal static bool CalibrateAnimal(EntityProperties entity, FoodCatalog catalog)
    {
        if (entity.Code?.Domain != "game" || !float.IsFinite(entity.Weight) || entity.Weight <= 0
            || entity.Server?.BehaviorsAsJsonObj is not { } behaviors) return false;
        var index = Array.FindIndex(behaviors, b => b["code"].AsString() == "harvestable");
        if (index < 0 || behaviors[index]["seraphMeatYield"].AsBool()) return false;
        var copy = JsonNode.Parse(behaviors[index].ToString()!)!.AsObject();
        if (copy["drops"] is not JsonArray drops) return false;
        var meats = new List<(DataObject Drop, double Mass, double Mean)>();
        var species = entity.Code.Path.Split('-')[0];
        var fatAdjusted = false;
        var poultry = false;
        foreach (var drop in drops.OfType<DataObject>())
        {
            var code = drop["code"]?.GetValue<string>();
            if (code is null) continue;
            if (!code.Contains(':')) code = entity.Code.Domain + ":" + code;
            if (code == "game:fat" && drop["quantity"] is DataObject quantity)
                fatAdjusted |= IncreaseFat(quantity, species, entity.Weight);
            if (!IsRawMeat(code)) continue;
            var profile = catalog.Find(new ItemStack(new Item { Code = new(code) }));
            var mean = drop["quantity"]?["avg"]?.GetValue<double>() ?? 0;
            if (profile is not { PortionG: > 0 } || mean <= 0) continue;
            meats.Add((drop, profile.PortionG, mean));
            poultry |= code == "game:poultry-raw";
        }
        var originalMass = meats.Sum(m => m.Mass * m.Mean);
        if (originalMass <= 0 && !fatAdjusted) return false;
        // Share one live-weight budget across cuts. Native condition and loot modifiers apply later.
        var factor = originalMass > 0 ? entity.Weight * 1000 * MeatFraction(species, poultry) / originalMass : 1;
        foreach (var (drop, _, mean) in meats)
        {
            drop["quantity"]!["avg"] = mean * factor;
            if (drop["quantity"]!["var"] is { } variance)
                drop["quantity"]!["var"] = variance.GetValue<double>() * factor;
        }
        copy["seraphMeatYield"] = true;
        var replacement = (JsonObject[])behaviors.Clone();
        replacement[index] = JsonObject.FromJson(copy.ToJsonString());
        entity.Server.BehaviorsAsJsonObj = replacement;
        return true;
    }

    // Only scale an existing, resolved roll. Keep the native species/age differences,
    // then let field harvesting or the skinning hook apply condition and efficiency once.
    private static bool IncreaseFat(DataObject quantity, string species, double kg)
    {
        var mean = quantity["avg"]?.GetValue<double>() ?? 0;
        if (mean <= 0) return false;
        var extra = species switch
        {
            "pig" => Math.Min(2 * mean, kg / 37.5 + Math.Max(0, mean - 2)),
            "bear" => Math.Min(6, kg / 80),
            "deer" or "tameddeer" or "semitameddeer" or "moose" => Math.Min(4, kg / 125),
            "goat" or "sheep" => Math.Min(2, kg / 100),
            _ => 0
        };
        if (extra <= 0) return false;
        quantity["avg"] = mean + extra;
        return true;
    }
}
