using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Seraph;
using Seraph.Client;
using Seraph.Server;
using Seraph.World;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

internal static class PieNutritionChecks
{
    internal static void Run()
    {
        Assembly.Load("VintagestoryLib");
        BedRestChecks.InitializeTranslations();
        TooltipText.InitializeMainThread();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var catalogPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../assets/vsslssmod/config/foods.json"));
        var catalog = JsonSerializer.Deserialize<FoodCatalog>(File.ReadAllText(catalogPath))!;
        var bridge = (SeraphClientBridge)RuntimeHelpers.GetUninitializedObject(typeof(SeraphClientBridge));
        typeof(SeraphClientBridge).GetProperty("Foods", fields)!.SetValue(bridge, catalog);
        var mod = new SeraphModSystem();
        typeof(SeraphModSystem).GetProperty("ClientBridge")!.SetValue(mod, bridge);
        var recipes = new RecipeRegistrySystem();
        var loader = (IModLoader)RoutingProxy.Make(typeof(IModLoader), (m, _) => m.Name == "GetModSystem"
            ? m.GetGenericArguments()[0] == typeof(RecipeRegistrySystem) ? recipes : mod : null);
        var items = new[] {
            new Item { Code = new("game:dough-spelt"), ItemId = 1, CollectibleBehaviors = [],
                NutritionProps = new() { FoodCategory = EnumFoodCategory.Grain, Satiety = 120 } },
            new Item { Code = new("game:vegetable-onion"), ItemId = 2, CollectibleBehaviors = [],
                NutritionProps = new() { FoodCategory = EnumFoodCategory.Vegetable, Satiety = 100 } }
        };
        var diagnostics = new List<string>();
        var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (m, a) => {
            if (m.Name == "Debug") diagnostics.Add(string.Join(" ", (a ?? []).Select(value =>
                value is object[] values ? string.Join(" ", values) : value?.ToString())));
            return null;
        });
        ICoreClientAPI api = null!;
        var world = (IClientWorldAccessor)RoutingProxy.Make(typeof(IClientWorldAccessor), (m, a) => m.Name switch {
            "get_Api" => api, "get_Side" => EnumAppSide.Client,
            "GetItem" => items.FirstOrDefault(i => a![0] is int id ? i.ItemId == id : i.Code.ToString() == a[0]!.ToString()),
            _ => null
        });
        api = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_ModLoader" => loader, "get_Logger" => logger, _ => null
        });
        foreach (var item in items) typeof(CollectibleObject).GetField("api", fields)!.SetValue(item, api);
        CheckBaking(catalog, world, items);
        using var tooltips = new NativeFoodTooltips();
        var originalLocale = Lang.CurrentLocale;
        try
        {
            foreach (var (stage, level, moisture) in new[] {
                ("raw", 0, 1d), ("partbaked", 1, .50), ("perfect", 2, .327),
                ("charred", 3, .20), ("addonstage", 2, .327) })
            {
                var block = new BlockPie { Code = new("addon:pie-" + stage), BlockId = 3 };
                var pie = new ItemStack(block);
                if (stage == "addonstage") pie.Attributes.SetInt("bakeLevel", level);
                ItemStack[] contents = [new(items[0], 2), new(items[1], 2)];
                var actual = catalog.MealComposition(world, pie, contents, true);
                var dough = catalog.Composition(contents[0], 2, world: world, inMeal: true, cooked: level >= 2);
                var filling = catalog.Composition(contents[1], 2, world: world, inMeal: true, cooked: level >= 2);
                var dry = dough.MassG - dough.WaterL * 1000;
                var crustWater = level == 0 ? dough.WaterL : dry * moisture / (1 - moisture) / 1000;
                Check(Math.Abs(actual.WaterL - filling.WaterL - crustWater) < 1e-9
                    && Math.Abs(actual.MassG - filling.MassG - dry - crustWater * 1000) < 1e-8,
                    $"Incorrect {stage} pie water or edible mass.");
                Check(Math.Abs(actual.EnergyKJ - filling.EnergyKJ - dough.EnergyKJ) < 1e-8
                    && actual.Nutrients.Zip(filling.Nutrients.Zip(dough.Nutrients))
                        .All(n => Math.Abs(n.First - n.Second.First - n.Second.Second) < 1e-8),
                    $"Evaporation changed {stage} pie nutrients.");
            }
            var customCrust = new Item { Code = new("game:fruit-redapple"), ItemId = 4,
                Attributes = JsonObject.FromJson("{\"inPieProperties\":{\"partType\":\"Crust\"}}"),
                CollectibleBehaviors = [], NutritionProps = new() { FoodCategory = EnumFoodCategory.Fruit, Satiety = 100 } };
            var customFilling = new Item { Code = new("game:dough-spelt"), ItemId = 5,
                Attributes = JsonObject.FromJson("{\"inPieProperties\":{\"partType\":\"Filling\"}}"),
                CollectibleBehaviors = [], NutritionProps = new() { FoodCategory = EnumFoodCategory.Grain, Satiety = 120 } };
            var customPie = new ItemStack(new BlockPie { Code = new("addon:pie-perfect"), BlockId = 3 });
            var customParts = new[] { new ItemStack(customCrust), new ItemStack(customFilling) };
            var customResult = catalog.MealComposition(world, customPie, customParts, true);
            var crustDose = catalog.Composition(customParts[0], 1, world: world, inMeal: true, cooked: true);
            var fillingDose = catalog.Composition(customParts[1], 1, world: world, inMeal: true, cooked: true);
            var customDry = crustDose.MassG - crustDose.WaterL * 1000;
            Check(Math.Abs(customResult.WaterL - fillingDose.WaterL - customDry * .327 / .673 / 1000) < 1e-9,
                "Modded crust and filling roles were not respected.");
            foreach (var code in new[] { "game:pie-perfect", "addon:onionpie-perfect" })
            {
                var block = new BlockPie { Code = new(code), BlockId = 3, Attributes = JsonObject.FromJson("{}") };
                var behavior = new FoodInfoBehavior(block);
                block.CollectibleBehaviors = [behavior];
                typeof(CollectibleObject).GetField("api", fields)!.SetValue(block, api);
                var pie = new ItemStack(block);
                block.SetContents(pie, [new(items[0], 2), new(items[1], 2), new(items[1], 2),
                    new(items[1], 2), new(items[1], 2), new(items[0], 2)]);
                pie.Attributes.SetInt("pieSize", 4);
                var whole = catalog.MealComposition(world, pie, block.GetNonEmptyContents(world, pie), true);
                Check(whole.Mapped && !whole.HasUnmapped && whole.EnergyKJ > 0, "Onion pie ingredients were unmapped.");
                var parts = block.GetNonEmptyContents(world, pie);
                var open = catalog.MealComposition(world, pie, parts[..5], true);
                var top = catalog.Composition(parts[5], 2, world: world, inMeal: true, cooked: true);
                Check(whole.ReserveBonusPercent == 5 && open.ReserveBonusPercent == 0
                    && Math.Abs(whole.EnergyKJ - open.EnergyKJ - top.EnergyKJ) < 1e-7, "Covered pie bonus or energy incorrect.");
                for (var i = 0; i < whole.Nutrients.Length; i++)
                {
                    var multiplier = Seraph.Core.Framework.Nutrients.All[i].IsMicro ? 1.05 : 1;
                    Check(Math.Abs(whole.Nutrients[i] - (open.Nutrients[i] + top.Nutrients[i]) * multiplier) < 1e-7,
                        "Covered pie changed the wrong nutrients.");
                }
                foreach (var stage in new[] { "raw", "partbaked", "charred" })
                {
                    var other = new ItemStack(new BlockPie { Code = new("game:pie-" + stage), BlockId = 3 });
                    Check(catalog.MealComposition(world, other, parts, true).ReserveBonusPercent == 0,
                        $"Incorrect bonus for {stage} pie.");
                }
                foreach (var locale in new[] { "en", "zh-cn" })
                {
                    Lang.ChangeLanguage(locale);
                    AssertTooltip(pie, 1);
                    ItemStack? remaining = pie.Clone();
                    for (var sliceIndex = 0; sliceIndex < 4; sliceIndex++)
                    {
                        var slice = BlockPie.TakeSlice(ref remaining)!;
                        AssertTooltip(slice, .25);
                        if (remaining is not null) AssertTooltip(remaining, (3 - sliceIndex) / 4d);
                    }
                    Check(remaining is null, "Native cutting left a fifth slice.");
                    var invalid = pie.Clone();
                    invalid.Attributes.SetFloat("quantityServings", 0);
                    var invalidText = new StringBuilder();
                    behavior.GetHeldItemInfo(new DummySlot(invalid), invalidText, world, false);
                    Check(invalidText.Length == 0, "Empty explicit servings used the pie-size fallback.");
                }
                void AssertTooltip(ItemStack stack, double fraction)
                {
                    var text = new StringBuilder();
                    block.GetHeldItemInfo(new DummySlot(stack), text, world, false);
                    var result = Regex.Replace(text.ToString(), @"\s+", "");
                    var title = Regex.Replace(Lang.Get("vsslssmod:food-title"), @"\s+", "");
                    Check(result.Split(title).Length == 2, "Native pie tooltip omitted or duplicated nutrition. "
                        + result + " " + string.Join(" ", diagnostics));
                    var energy = (whole.EnergyKJ * fraction / 4.184).ToString("0.##", CultureInfo.InvariantCulture);
                    var bonus = Regex.Replace(Lang.Get("vsslssmod:food-reserve-bonus", 5), @"\s+", "");
                    Check(result.Split(bonus).Length == 2, "Whole or cut pie lost or duplicated reserve bonus.");
                    Check(result.Contains(energy, StringComparison.Ordinal), "Pie tooltip lost the remaining ingredient fraction.");
                }
            }
            Check(diagnostics.Count == 0, "Pie tooltip hid an exception: " + string.Join(" ", diagnostics));
        }
        finally { Lang.ChangeLanguage(originalLocale); }
        Console.WriteLine("PASS native and modded onion pie tooltips, whole pies, all four cuts, explicit servings and bilingual nutrition");
    }

    private static void CheckBaking(FoodCatalog catalog, IWorldAccessor world, Item[] items)
    {
        var api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_Side" => EnumAppSide.Server, _ => null
        });
        ItemStack Pie(string stage)
        {
            var block = new BlockPie { Code = new("game:pie-" + stage), BlockId = 3 };
            typeof(CollectibleObject).GetField("api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(block, api);
            return new ItemStack(block);
        }
        FoodDose Dose(ItemStack pie) =>
            catalog.MealComposition(world, pie, ((BlockPie)pie.Block).GetNonEmptyContents(world, pie), true);
        var previous = BlockPie.TopCrustTypes;
        using var bridge = new NativeFoodBridge();
        try
        {
            BlockPie.TopCrustTypes = [new() { Code = "full", ShapeElement = "full" }];
            var raw = Pie("raw");
            raw.Attributes.SetInt("pieSize", 4);
            var dough = new ItemStack(items[0], 2);
            var filling = new ItemStack(items[1], 2);
            filling.Attributes.SetString("extra", "keep");
            foreach (var stack in new[] { raw, dough, filling })
                PathogenMetadata.Write(stack, new Dictionary<string, double> { ["ecoli"] = .1 });
            ((BlockPie)raw.Block).SetContents(raw, [dough, filling, null!, null!, null!, null!]);
            var partial = Pie("partbaked");
            ((BlockPie)raw.Block).OnBaked(raw, partial);
            Check(Math.Abs(Dose(partial).PathogenDose["ecoli"] - .5) < 1e-8, "Partial baking cleared contamination.");
            var done = Pie("perfect");
            ((BlockPie)partial.Block).OnBaked(partial, done);
            var parts = ((BlockPie)done.Block).GetContents(world, done);
            Check(Dose(done).PathogenDose.Count == 0 && !done.Attributes.HasAttribute(PathogenMetadata.Key)
                && parts.Take(2).All(p => !p.Attributes.HasAttribute(PathogenMetadata.Key)), "Baking retained pathogens.");
            var expected = catalog.MealComposition(world, done, [dough, filling], true);
            Check(parts.Length == 6 && parts[1].Attributes.GetString("extra") == "keep"
                && Dose(done).EnergyKJ == expected.EnergyKJ && Dose(done).Nutrients.SequenceEqual(expected.Nutrients)
                && Dose(partial).PathogenDose.Count > 0, "Baking changed the input or recipe.");
            ItemStack? rest = done.Clone();
            for (var i = 0; i < 4; i++)
                Check(Dose(BlockPie.TakeSlice(ref rest)!).PathogenDose.Count == 0, "Slice restored raw contamination.");
            PathogenMetadata.Write(parts[1], new Dictionary<string, double> { ["shigella"] = .2 });
            Check(Dose(done).PathogenDose["shigella"] == .4, "Reading a baked pie erased later contamination.");
            var charred = Pie("charred");
            ((BlockPie)done.Block).OnBaked(done, charred);
            Check(Dose(charred).PathogenDose.Count == 0, "Further baking did not clear contamination.");
        }
        finally { BlockPie.TopCrustTypes = previous; }
        Console.WriteLine("PASS native pie heat transitions, nested contamination, slices and later exposure");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
