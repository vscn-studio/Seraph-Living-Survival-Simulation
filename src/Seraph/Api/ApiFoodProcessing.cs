using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.Api;

internal static class ApiFoodProcessing
{
    internal static FoodProfile Compose(FoodCatalog catalog, ItemStack output,
        IReadOnlyList<FoodIngredientV1> ingredients, FoodProcessingV1 process)
    {
        if (output.StackSize <= 0 || ingredients.Count is 0 or > 64) throw new ArgumentException("Invalid output or ingredient count.");
        var parts = new List<(FoodProfile Profile, double Mass)>();
        foreach (var input in ingredients)
        {
            ApiData.Amount(input.Quantity);
            var stack = input.Stack.Clone();
            var profile = catalog.Find(stack);
            if (profile is null && stack.Collectible.Code.ToString() == "game:waterportion")
                profile = new() { PortionG = 1000, WaterGPer100G = 100,
                    MicroPer100G = FoodMicronutrients.Daily.Keys.ToDictionary(k => k, _ => 0d) };
            if (profile is null) throw new ArgumentException("Missing ingredient composition: " + stack.Collectible.Code);
            var units = ApiData.LiquidUnits(stack, input.Litres);
            var quantity = FoodCatalog.EdibleQuantity(stack, input.Quantity);
            var mass = input.Litres ? quantity * 1000 * profile.Density
                : units is { } perLitre ? quantity / perLitre * 1000 * profile.Density : quantity * profile.PortionG;
            ApiData.Amount(mass, 1e6);
            parts.Add((ApiData.Copy(profile), mass));
        }
        var totalMass = parts.Sum(p => p.Mass);
        var waterMass = parts.Sum(p => p.Mass * p.Profile.WaterGPer100G / 100);
        var finalMass = process.FinalMassG ?? totalMass;
        ApiData.Amount(finalMass, 1e6);
        if (finalMass < totalMass - waterMass - 1e-8 || finalMass > totalMass + 1e-8)
            throw new ArgumentException("FinalMassG may remove water only; include added water as an ingredient.");
        var retention = process.MicronutrientRetention;
        if (retention is not null && retention.Any(p => !FoodMicronutrients.Daily.ContainsKey(p.Key)
            || !double.IsFinite(p.Value) || p.Value is < 0 or > 1)) throw new ArgumentException("Invalid nutrient retention.");
        double Weighted(System.Func<FoodProfile, double> value) => parts.Sum(p => value(p.Profile) * p.Mass) / finalMass;
        var prepared = new[] { "raw", "milled", "dough", "prepared", "as-served", "juice", "ground", "pickled", "soaked" };
        // Apply losses before weighting reserve yields, since heated and already cooked
        // ingredients may have different retention and different reserve multipliers.
        foreach (var part in parts)
            foreach (var key in part.Profile.MicroPer100G.Keys.ToArray())
                part.Profile.MicroPer100G[key] *= retention?.GetValueOrDefault(key, 1)
                    ?? (process.Heat && prepared.Contains(part.Profile.Preparation) ? FoodMicronutrients.CookingRetention.GetValueOrDefault(key, 1) : 1);
        var profileOut = new FoodProfile {
            Codes = [output.Collectible.Code.ToString()], PortionG = finalMass / output.StackSize,
            Source = "Addon actual ingredients", Coverage = "recipe", PortionBasis = "Actual ingredient mass divided by output item count",
            Preparation = process.Heat || parts.All(p => !prepared.Contains(p.Profile.Preparation)) ? "cooked" : "prepared",
            WaterGPer100G = Math.Clamp((waterMass - (totalMass - finalMass)) / finalMass * 100, 0, 100),
            AlcoholGPer100G = Weighted(p => p.AlcoholGPer100G ?? 0),
            SodiumMgPer100G = Weighted(p => p.SodiumMgPer100G), PotassiumMgPer100G = Weighted(p => p.PotassiumMgPer100G),
            EntericHazardPer100G = process.Heat ? 0 : Weighted(p => p.EntericHazardPer100G),
            Per100G = parts.SelectMany(p => p.Profile.Per100G.Keys).Distinct().ToDictionary(k => k, k => Weighted(p => p.Per100G.GetValueOrDefault(k))),
            // Unknown micro values remain unknown. Missing data is never converted to a measured zero.
            MicroPer100G = FoodMicronutrients.Daily.Keys.Where(k => parts.All(p => p.Profile.MicroPer100G.ContainsKey(k)))
                .ToDictionary(k => k, k => Weighted(p => p.MicroPer100G[k])),
            MicroReserveScale = FoodMicronutrients.CombineReserveScales(parts)
        };
        if (BlockLiquidContainerBase.GetContainableProps(output) is { } liquid)
        {
            if (!float.IsFinite(liquid.ItemsPerLitre) || liquid.ItemsPerLitre <= 0) throw new ArgumentException("Invalid output liquid units.");
            profileOut.Density = profileOut.PortionG * liquid.ItemsPerLitre / 1000;
        }
        profileOut.EnergyKJPer100G = FoodGroupFallback.EnergyPer100G(profileOut);
        return ApiData.Profile(profileOut);
    }
}
