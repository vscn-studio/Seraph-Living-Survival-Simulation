using System.Globalization;
using System.Text;
using Seraph.Core.Framework;
using Seraph.Server;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace Seraph.Client;

/// <summary>Read-only projection of the server catalog using the same portion calculator as intake.</summary>
internal sealed class FoodInfoBehavior(CollectibleObject collectible) : CollectibleBehavior(collectible)
{
    private sealed class CatalogCodeIndex
    {
        internal readonly FoodCatalog Catalog;
        internal readonly FoodProfile[] Foods;
        private readonly HashSet<(string Domain, string Path)> exactCodes = [];
        private readonly Dictionary<string, string[]> wildcardPrefixesByDomain = new(StringComparer.Ordinal);
        private readonly string[] fallbackWildcards;

        internal CatalogCodeIndex(FoodCatalog catalog, FoodProfile[] foods)
        {
            Catalog = catalog;
            Foods = foods;
            Dictionary<string, List<string>>? wildcards = null;
            List<string>? fallback = null;
            foreach (var profile in foods)
            foreach (var pattern in profile.Codes)
            {
                var colon = pattern.IndexOf(':');
                if (!pattern.EndsWith('*'))
                {
                    if (colon >= 0) exactCodes.Add((pattern[..colon], pattern[(colon + 1)..]));
                    continue;
                }
                if (colon >= 0)
                {
                    var domain = pattern[..colon];
                    var prefix = pattern[(colon + 1)..^1];
                    wildcards ??= new(StringComparer.Ordinal);
                    if (!wildcards.TryGetValue(domain, out var list)) wildcards[domain] = list = [];
                    list.Add(prefix);
                }
                else
                {
                    fallback ??= [];
                    fallback.Add(pattern[..^1]);
                }
            }
            if (wildcards is not null)
                foreach (var (domain, list) in wildcards)
                    wildcardPrefixesByDomain[domain] = [.. list];
            fallbackWildcards = fallback is null ? [] : [.. fallback];
        }

        internal bool Matches(AssetLocation code)
        {
            if (exactCodes.Contains((code.Domain, code.Path))) return true;
            if (wildcardPrefixesByDomain.TryGetValue(code.Domain, out var prefixes))
            {
                for (var i = 0; i < prefixes.Length; i++)
                    if (code.Path.StartsWith(prefixes[i], StringComparison.Ordinal)) return true;
            }
            if (fallbackWildcards.Length > 0)
            {
                var full = code.ToString();
                for (var i = 0; i < fallbackWildcards.Length; i++)
                    if (full.StartsWith(fallbackWildcards[i], StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }

    private static CatalogCodeIndex? catalogIndex;

    private static bool HasCatalogProfile(FoodCatalog catalog, ItemStack stack)
    {
        if (stack.Attributes.Count > 0 && CraftedFoodNutrition.Read(stack) is not null) return true;
        var code = stack.Collectible?.Code;
        if (code is null) return false;
        var index = catalogIndex;
        if (index is null || !ReferenceEquals(index.Catalog, catalog) || !ReferenceEquals(index.Foods, catalog.Foods))
        {
            index = new CatalogCodeIndex(catalog, catalog.Foods);
            catalogIndex = index;
        }
        return index.Matches(code);
    }

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        // Creative-tab search and handbook caches can build descriptions on worker threads.
        // The game's TranslationService uses a non-concurrent dictionary, so our custom
        // localized nutrition text must only be composed on the client thread.
        if (!TooltipText.IsMainThread || world.Api is not ICoreClientAPI api || inSlot.Itemstack is not { } stack) return;
        try
        {
            if (stack.Attributes.Count > 0)
            {
                var salt = stack.Attributes.GetDouble(World.SaltResidueBehavior.Key);
                if (salt > 0) dsc.AppendLine(LocalizedText.Get("vsslssmod:salt-residue", salt.ToString("0.##"), (int)(salt / 20)));
            }
            var isWater = World.WaterQuality.IsWater(stack);
            AppendWaterInfo(api, world, dsc, stack, isWater);
            AppendFoodInfo(api, world, inSlot, dsc, stack, isWater);
        }
        catch (Exception ex)
        {
            // Tooltip generation is called by creative-search caches and by other mods.
            // A missing player or an evolving nutrient catalogue must never break that path.
            api.Logger.Debug("[vsslssmod] Food tooltip skipped for {0}: {1}", stack.Collectible?.Code, ex.Message);
        }
    }

    private static void AppendWaterInfo(ICoreClientAPI api, IWorldAccessor world, StringBuilder dsc, ItemStack stack, bool isWater)
    {
        ItemStack? liquid;
        if (isWater) liquid = stack;
        else if (stack.Block is BlockLiquidContainerBase container)
        {
            liquid = container.GetContent(stack);
            if (!World.WaterQuality.IsWater(liquid)) return;
        }
        else return;

        var pos = api.World.Player?.Entity?.Pos?.AsBlockPos;
        var ambient = pos is null ? 15 : World.WaterQuality.Ambient(world, pos);
        var batch = World.WaterQuality.ReadLiquidAt(world, liquid, ambient, new());
        if (batch is null) return;
        var lines = World.WaterInfoText.Lines(batch,
            (key, args) => LocalizedText.Get("vsslssmod:" + key, args), includeWaste: false);
        TooltipText.AppendItem(dsc, string.Join("\n", lines));
    }

    private void AppendFoodInfo(ICoreClientAPI api, IWorldAccessor world, ItemSlot inSlot, StringBuilder dsc, ItemStack stack, bool isWater)
    {
        var catalog = api.ModLoader.GetModSystem<SeraphModSystem>().ClientBridge?.Foods;
        if (catalog is null) return;
        var playerEntity = api.World.Player?.Entity;
        FoodDose? dose = null;
        var basis = "food-basis-item";
        if (stack.Block is BlockMeal meal)
        {
            var servings = FoodCatalog.MealServings(meal, world, stack);
            var contents = meal.GetNonEmptyContents(world, stack);
            if (!float.IsFinite(servings) || servings <= 0 || contents.Length == 0) return;
            basis = "food-basis-meal";
            dose = new();
            dose.Add(catalog.MealComposition(world, stack, contents, world.Api.GetCookingRecipe(stack.Attributes.GetString("recipeCode")) is null), Math.Min(1, servings));
        }
        else if (stack.Block is BlockLiquidContainerBase container)
        {
            var liquid = container.GetContent(stack);
            if (liquid is null || World.WaterQuality.IsWater(liquid)) return;
            var props = BlockLiquidContainerBase.GetContainableProps(liquid);
            if (props is null || !float.IsFinite(props.ItemsPerLitre) || props.ItemsPerLitre <= 0
                || liquid.Collectible.GetNutritionProperties(world, liquid, playerEntity) is null && !HasCatalogProfile(catalog, liquid)) return;
            basis = "food-basis-sip";
            dose = catalog.Composition(liquid, Math.Min(liquid.StackSize / (double)props.ItemsPerLitre,
                Math.Max(1 / props.ItemsPerLitre, container.DrinkPortionSize)), true, world, playerEntity);
        }
        else
        {
            if (isWater || !HasCatalogProfile(catalog, stack)
                && collObj.GetNutritionProperties(world, stack, playerEntity) is null) return;
            dose = catalog.Composition(stack, 1, collObj.MatterState == EnumMatterState.Liquid, world, playerEntity);
            if (collObj.MatterState == EnumMatterState.Liquid) basis = "food-basis-litre";
        }
        if (dose is null || !dose.Mapped) return;
        var nutrientValues = dose.Nutrients;
        var nutrientKnown = dose.Known;
        var nutrientDefinitions = Nutrients.All;
        if (nutrientValues is null || nutrientKnown is null || nutrientDefinitions.Length == 0) return;
        // Compact grouped lines; never emit leading/trailing blank paragraphs.
        var title = L("food-title");
        if (dsc.ToString().Contains(title, StringComparison.Ordinal)) return;
        var section = new StringBuilder();
        section.Append(title).Append(" · ").AppendLine(L(basis));
        if (double.IsFinite(dose.EnergyKJ) && Math.Round(dose.EnergyKJ, 2) > 0)
            section.AppendLine(L("food-energy-only", N(dose.EnergyKJ / 4.184)));
        if (double.IsFinite(dose.WaterL) && Math.Round(dose.WaterL * 1000, 2) > 0)
            section.AppendLine(L("food-water-only", N(dose.WaterL * 1000)));
        // Resolve by stable nutrient IDs.  The catalogue is intentionally allowed to
        // evolve (for example, removed B vitamins must not turn a tooltip into a
        // client crash when an external mod opens its creative-tab search cache).
        AppendGroup("food-group-macros", "carbohydrate", "protein", "fat");
        AppendGroup("food-group-minerals", "electrolytes", "calcium", "iron", "zinc");
        AppendGroup("food-group-vitamins", "a", "c", "bcomplex");
        if (dose.ReserveBonusPercent > 0)
            section.AppendLine(L("food-reserve-bonus", dose.ReserveBonusPercent));
        if (dose.MassG > 0) section.AppendLine(L("food-mass", N(dose.MassG)));
        if (dose.Ingredients.Length > 0)
            section.AppendLine(L("food-ingredients", string.Join(", ", dose.Ingredients)));
        if (!string.IsNullOrWhiteSpace(dose.Preparation))
            section.AppendLine(L("food-preparation", Preparation(dose.Preparation)));
        var risks = new List<string>();
        foreach (var pathogen in dose.PathogenDose.Where(p => p.Value > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
                     .OrderByDescending(p => p.Value))
        {
            var name = LocalizedText.TryGet("vsslssmod:pathogen-name-" + pathogen.Key, out var translated)
                ? translated : pathogen.Key;
            risks.Add(name + " " + N(pathogen.Value * 100) + "%");
        }
        if (risks.Count > 0) section.AppendLine(L("food-risk-pathogens", string.Join("、", risks)));
        if (dose.EntericHazard > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
            section.AppendLine(L("food-risk-enteric", N(dose.EntericHazard * 100)));
        if (dose.PlantPoison > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
            section.AppendLine(L("food-risk-plant-poison", N(dose.PlantPoison * 100)));
        if (dose.Spoilage > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
            section.AppendLine(L("food-spoilage", N(dose.Spoilage * 100)));
        if (dose.AlcoholG > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
            section.AppendLine(L("food-alcohol", N(dose.AlcoholG)));
        if (dose.SaltG > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
            section.AppendLine(L("food-salt", N(dose.SaltG)));
        if (dose.WasteG > Seraph.Core.Framework.PathogenLoads.StorageEpsilon)
            section.AppendLine(L("food-waste", N(dose.WasteG)));
        TooltipText.AppendItem(dsc, section.ToString());

        static string Preparation(string value) => value.ToLowerInvariant() switch {
            "raw" => L("food-preparation-raw"), "cooked" => L("food-preparation-cooked"),
            "smoked" => L("food-preparation-smoked"), "dried" => L("food-preparation-dried"),
            "as-served" => L("food-preparation-served"), _ => value };

        void AppendGroup(string group, params string[] ids)
        {
            var entries = ids.Select(id => {
                var sources = id == "ironzinc" ? new[] { "iron", "zinc" } : new[] { id };
                var indices = sources.Select(source => Array.FindIndex(nutrientDefinitions, n => n.Id == source))
                    .Where(i => i >= 0 && i < nutrientKnown.Length && i < nutrientValues.Length
                        && nutrientKnown[i] && double.IsFinite(nutrientValues[i])).ToArray();
                var value = id == "ironzinc" ? indices.Select(i => nutrientValues[i]).DefaultIfEmpty().Min() : indices.Sum(i => nutrientValues[i]);
                var definition = indices.Length > 0 ? nutrientDefinitions[indices[0]] : null;
                return (Id: id, Value: value, Definition: definition);
            }).Where(e => e.Definition is not null && Math.Round(e.Value, 2) > 0).ToArray();
            if (entries.Length == 0) return;
            // Explicit short lines avoid an over-wide unbreakable rich-text line.
            var column = 0;
            foreach (var entry in entries)
            {
                if (column == 0) section.Append(L(group)).Append(": ");
                else if (column % 2 == 0) section.Append('\n');
                else section.Append(" · ");
                section.Append("<font color=\"").Append(entry.Definition!.Color).Append("\">")
                    .Append(L("nutrient-short-" + entry.Id)).Append('(')
                    .Append(N(entry.Value) + " " + entry.Definition.Unit)
                    .Append(")</font>");
                column++;
            }
            section.Append('\n');
        }
    }
    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string L(string key, params object[] args) => LocalizedText.Get("vsslssmod:" + key, args);
}
