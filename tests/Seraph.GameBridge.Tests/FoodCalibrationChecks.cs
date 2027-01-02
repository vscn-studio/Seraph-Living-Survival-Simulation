using System.Text.Json;
using Seraph.Server;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

internal static class FoodCalibrationChecks
{
    internal static void Run(FoodCatalog catalog)
    {
        ItemStack Stack(string code, int count = 1) => new(new Item { Code = new(code) }, count);
        FoodProfile Profile(string code) => catalog.Find(Stack(code))!;
        double Amount(FoodProfile p, string key, double mass) => (p.Per100G.TryGetValue(key, out var v) ? v : p.MicroPer100G[key]) * mass / 100;
        void Near(double a, double b) { if (Math.Abs(a - b) > 1e-7) throw new Exception($"Calibration budget {a} != {b}"); }
        var milk = Profile("game:milkportion"); var meat = Profile("game:redmeat-raw");
        var bones = catalog.Composition(Stack("vsslssmod:softfishbone"), 1);
        Near(3.5, bones.Nutrients[Nutrients.IndexOf("calcium")]);
        Near(.01, bones.FishBoneRisk);
        var half = new FoodDose();
        half.Add(bones, .5);
        Near(1 - bones.FishBoneRisk, Math.Pow(1 - half.FishBoneRisk, 2));
        var frame = FrameworkState.Create("fishbone-test");
        var fillet = catalog.Composition(Stack("game:fish-cooked"), 1);
        if (fillet.SwallowFishBones(frame, 0, out var hit) != frame || hit) throw new Exception("Fish fillet rolled a bone injury.");
        var injuries = 0;
        for (ulong seed = 1; seed <= 10000; seed++)
        {
            var eaten = bones.SwallowFishBones(frame with { RandomState = seed }, 0, out hit);
            if (!hit) continue;
            injuries++;
            Near(.25, eaten.Pain);
            Near(.125, Treatments.Pain(eaten with { TreatmentClockBioSeconds = 3600 }));
            Near(0, Treatments.Pain(eaten with { TreatmentClockBioSeconds = 7200 }));
        }
        if (injuries is < 50 or > 150) throw new Exception("Unexpected fish bone injury frequency: " + injuries);
        Near(32.445, Amount(milk, "protein", 1030)); Near(250, meat.PortionG);
        Near(46.475, Amount(meat, "protein", meat.PortionG));
        var cooked = Profile("game:redmeat-cooked");
        var cracklings = catalog.Composition(Stack("vsslssmod:cracklings"), 3);
        var rendered = catalog.Composition(Stack("game:fat-rendered"), 1);
        foreach (var code in new[] { "game:redmeat-raw", "game:bushmeat-raw", "butchering:primemeat-raw" })
        {
            var input = catalog.Composition(Stack(code), 4, cooked: true);
            Near(input.Nutrients[2], rendered.Nutrients[2] + cracklings.Nutrients[2]);
            Near(input.Nutrients[1], rendered.Nutrients[1] + cracklings.Nutrients[1]);
            Near(input.EnergyKJ, rendered.EnergyKJ + cracklings.EnergyKJ);
        }
        foreach (var key in new[] { "protein", "fat", "ironMg", "zincMg" })
            Near(Amount(meat, key, meat.PortionG), Amount(cooked, key, cooked.PortionG));
        var powder = Profile("pemmican:longmilk-dry");
        foreach (var key in new[] { "protein", "fat", "calciumMg", "ironMg", "zincMg" })
            Near(Amount(milk, key, 1030), Amount(powder, key, powder.PortionG));
        Near(100, Amount(Profile("pemmican:syrup-sugar"), "carbohydrate", 1040));
        foreach (var (rawCode, preparedCode) in new[] {
            ("pemmican:vegetable-potato-raw", "pemmican:roastvegetable-potato-perfect"),
            ("pemmican:vegetable-corn-raw", "pemmican:bread-corn-perfect"),
            ("primitivesurvival:fisheggs-raw-ovulated", "primitivesurvival:fisheggscooked"),
            ("primitivesurvival:crabmeat-raw", "primitivesurvival:crabmeat-cooked"),
            ("game:cattailroot", "game:vegetable-cookedcattailroot") })
        {
            var input = catalog.Composition(Stack(rawCode), 1);
            var result = catalog.Composition(Stack(preparedCode), 1);
            Near(input.EnergyKJ, result.EnergyKJ);
            for (var i = 0; i < 5; i++) Near(input.Nutrients[i], result.Nutrients[i]);
            if (input.EnergyKJ <= 0 || result.WaterL >= input.WaterL)
                throw new Exception($"Missing energy or water loss for {preparedCode}");
        }
        foreach (var veg in new[] { "onion", "carrot", "pumpkin", "turnip", "parsnip", "cabbage", "bambooshoot" })
        {
            var stack = Stack("game:vegetable-" + veg);
            var before = catalog.Composition(stack, 1);
            var after = catalog.Composition(stack, 1, cooked: true, inMeal: true);
            Near(before.EnergyKJ, after.EnergyKJ);
            var index = Seraph.Core.Framework.Nutrients.IndexOf("c");
            Near(before.Nutrients[index] * .5, after.Nutrients[index]);
        }
        Near(catalog.Composition(Stack("game:honeycomb"), 1).EnergyKJ,
            catalog.Composition(Stack("game:honeyportion"), .2, litres: true).EnergyKJ);
        foreach (var (code, percent) in new[] {
            ("game:cheese-cheddar-4slice", 8), ("game:cheese-blue-1slice", 10),
            ("pemmican:mushroompatebar", 8), ("pemmican:pemmican-salt", 5),
            ("pemmican:pemmican-cooked", 5), ("pemmican:pemmican-bar", 0),
            ("game:vegetable-onion", 0), ("game:bread-rye-perfect", 0) })
        {
            var stack = Stack(code);
            var baseDose = catalog.Composition(stack, 1, inMeal: true);
            var eaten = catalog.Composition(stack, 1);
            if (baseDose.ReserveBonusPercent != 0 || eaten.ReserveBonusPercent != percent || !eaten.Mapped)
                throw new Exception($"Incorrect reserve bonus for {code}");
            Near(baseDose.EnergyKJ, eaten.EnergyKJ);
            Near(baseDose.MassG, eaten.MassG);
            Near(baseDose.WaterL, eaten.WaterL);
            for (var i = 0; i < baseDose.Nutrients.Length; i++)
                Near(baseDose.Nutrients[i] * (Seraph.Core.Framework.Nutrients.All[i].IsMicro ? 1 + percent / 100d : 1),
                    eaten.Nutrients[i]);
        }
        foreach (var kind in new[] { "cheddar", "blue" })
        {
            var wheel = catalog.Composition(Stack($"game:cheese-{kind}-4slice"), 1);
            var sliced = catalog.Composition(Stack($"game:cheese-{kind}-1slice"), 4);
            for (var i = 0; i < wheel.Nutrients.Length; i++) Near(wheel.Nutrients[i], sliced.Nutrients[i]);
        }
        Console.WriteLine("PASS specialty food reserve bonuses, cutting, energy conservation and ingredient exclusion");
        BloodReserveBalance(catalog);

        double VitaminA(string code, bool cooked = false) =>
            catalog.Composition(Stack(code), 1, cooked: cooked).Nutrients[Seraph.Core.Framework.Nutrients.IndexOf("a")];
        Near(4.6, VitaminA("butchering:offal-bloody"));
        Near(4.6, VitaminA("butchering:offal-clean"));
        Near(3.68, VitaminA("butchering:offal-clean", cooked: true));
        foreach (var kind in new[] { "bloodsausage", "blackpudding" })
        {
            var code = $"butchering:sausage-{kind}-";
            if (VitaminA(code + "raw") < VitaminA("butchering:offal-clean"))
                throw new Exception($"{kind} lost the vitamin A from its offal ingredient");
            Near(VitaminA(code + "raw") * .8, VitaminA(code + "cooked"));
            Near(VitaminA(code + "cooked"), VitaminA(code + "smoked"));
        }

        var original = JsonObject.FromJson("""{"code":"harvestable","drops":[{"code":"redmeat-raw","quantity":{"avg":9,"var":1.5}},{"code":"hide-raw-medium","quantity":{"avg":1,"var":0}}]}""");
        var pig = new EntityProperties { Code = new("game:pig-eurasian-adult-male"), Weight = 150,
            Server = new EntityServerProperties([original], new()) };
        if (!FoodCalibration.CalibrateAnimal(pig, catalog)) throw new Exception("Pig harvest was not calibrated");
        var drops = pig.Server.BehaviorsAsJsonObj[0]["drops"].AsArray()!;
        Near(37500, drops[0]["quantity"]["avg"].AsDouble() * meat.PortionG);
        Near(25, drops[0]["quantity"]["var"].AsDouble());
        Near(1, drops[1]["quantity"]["avg"].AsDouble());
        Near(9, original["drops"].AsArray()![0]["quantity"]["avg"].AsDouble());
        if (FoodCalibration.CalibrateAnimal(pig, catalog)) throw new Exception("Yield calibration applied twice");

        foreach (var (code, kg, initial, expected) in new[] {
            ("pig-eurasian-adult-female", 150, 2d, 6d), ("pig-eurasian-elder-male", 150, 4d, 10d),
            ("bear-brown-adult-male", 505, 3d, 9d), ("deer-moose-adult-male", 650, 2d, 6d),
            ("sheep-bighorn-adult-male", 130, 1d, 2.3), ("wolf-adult", 76, 1.25, 1.25) })
        {
            var behavior = JsonObject.FromJson(JsonSerializer.Serialize(new { code = "harvestable",
                drops = new[] { new { code = "game:fat", quantity = new { avg = initial, @var = .3 } } } }));
            var animal = new EntityProperties { Code = new("game:" + code), Weight = kg, Server = new([behavior], new()) };
            FoodCalibration.CalibrateAnimal(animal, catalog);
            var quantity = animal.Server.BehaviorsAsJsonObj[0]["drops"].AsArray()![0]["quantity"];
            Near(expected, quantity["avg"].AsDouble());
            Near(.3, quantity["var"].AsDouble());
            if (FoodCalibration.CalibrateAnimal(animal, catalog)) throw new Exception("Repeated fat calibration");
        }

        foreach (var (code, weight, kind, grams) in new[] {
            ("chicken-hen", .8f, "poultry", 240),
            ("hare-adult", 4f, "redmeat", 1000),
            ("sheep-bighorn-adult-male", 130f, "redmeat", 26000),
            ("goat-angora-adult-female", 90f, "redmeat", 18000),
            ("gazelle-adult", 67f, "redmeat", 13400),
            ("deer-whitetail-adult-male", 100f, "redmeat", 20000),
            ("deer-elk-adult-male", 450f, "redmeat", 90000),
            ("tameddeer-elk-adult", 450f, "redmeat", 90000),
            ("semitameddeer-elk-adult", 450f, "redmeat", 90000),
            ("bear-brown-adult-male", 505f, "bushmeat", 75750),
            ("wolf-adult", 76f, "bushmeat", 7600),
            ("fox-adult", 6f, "bushmeat", 600),
            ("hyena-adult", 81f, "bushmeat", 8100),
            ("raccoon-adult", 15f, "bushmeat", 1500),
            ("fish-test", 10f, "fish", 300) })
        {
            var rawCode = $"game:{kind}-raw";
            var definition = JsonObject.FromJson(original.ToString()!.Replace("redmeat-raw", rawCode));
            var animal = new EntityProperties { Code = new("game:" + code), Weight = weight,
                Server = new EntityServerProperties([definition], new()) };
            if (!FoodCalibration.CalibrateAnimal(animal, catalog)) throw new Exception($"Missing yield for {code}");
            var result = animal.Server.BehaviorsAsJsonObj[0]["drops"].AsArray()!;
            Near(grams, result[0]["quantity"]["avg"].AsDouble() * Profile(rawCode).PortionG);
            Near(1, result[1]["quantity"]["avg"].AsDouble());
        }
        NativeHarvest(catalog);

        // A shared finished code must preserve cheap and rich input choices separately.
        var lean = Stack("game:grain-rice", 64); var rich = Stack("game:grain-flax", 64);
        FoodProfile Make(ItemStack input)
        {
            var output = Stack("pemmican:nutribar-general", 2);
            var recipe = new GridRecipe { ResolvedIngredients = [new MatchingIngredient(input, 2).WithQuantity()] };
            CraftedFoodNutrition.Capture(catalog, [new DummySlot(input)], output, recipe);
            var receipt = CraftedFoodNutrition.Read(output) ?? throw new Exception("Crafting did not retain input identity");
            foreach (var key in new[] { "protein", "fat", "zincMg", "vitaminAUgRAE" })
                Near(Amount(Profile(input.Collectible.Code.ToString()), key, 50), Amount(receipt, key, receipt.PortionG));
            if (input.StackSize != 64) throw new Exception("Metadata capture consumed inventory");
            return receipt;
        }
        var riceBar = Make(lean); var flaxBar = Make(rich);
        if (riceBar.Per100G["fat"] >= flaxBar.Per100G["fat"]) throw new Exception("Shared output upgraded rice into flax");
        var raw = Stack("pemmican:caramel-raw");
        var source = CraftedFoodNutrition.Combine(raw.Collectible.Code.ToString(), [(Profile("game:fruit-cherry"), 400)], 1, "raw");
        raw.Attributes.SetString(CraftedFoodNutrition.Key, JsonSerializer.Serialize(source));
        var dried = Stack("pemmican:caramel-dry"); CraftedFoodNutrition.Transfer(catalog, raw, dried);
        var preserved = CraftedFoodNutrition.Read(dried)!;
        foreach (var key in new[] { "protein", "carbohydrate", "ironMg", "zincMg" })
            Near(Amount(source, key, source.PortionG), Amount(preserved, key, preserved.PortionG));
        Near(Amount(source, "vitaminCMg", source.PortionG) * .5, Amount(preserved, "vitaminCMg", preserved.PortionG));
        if (preserved.PortionG >= source.PortionG) throw new Exception("Drying failed to remove water");
        Console.WriteLine("PASS meat yield, independent zinc, milk/starch/sugar budgets and selected crafting ingredient conservation");
    }

    private static void NativeHarvest(FoodCatalog catalog)
    {
        using var bridge = new NativeFoodBridge();
        var press = new BlockEntityFruitPress();
        var squeeze = HarmonyLib.AccessTools.Method(typeof(BlockEntityFruitPress), "updateSqueezeRel");
        foreach (var (code, litres, frame, shouldPress) in new[] {
            ("pemmican:pressedmash-corn", 8 * (double).00125f, 99, true), ("pemmican:pressedmash-corn", .02, 99, true),
            ("pemmican:pressedmash-corn", 7 * (double).00125f, 99, false), ("pemmican:pressedmash-corn", .01, 98, false),
            ("game:pressedmash-olive", .011, 99, true), ("cottageindustry:oilcake-flax", .0165, 99, true),
            ("vsslssmod:oilmash-soybean", .01, 99, true),
            ("vsslssmod:oilmash-sunflower", .02, 99, true), ("vsslssmod:oilmash-peanut", .04, 99, true),
            ("game:pressedmash-apple", .01, 99, false) })
        {
            var mash = press.MashSlot.Itemstack = new ItemStack(new Item { Code = new(code) });
            mash.Attributes.SetDouble("juiceableLitresLeft", litres);
            squeeze.Invoke(press, [new RunningAnimation { Animation = new Animation { QuantityFrames = 100 }, CurrentFrame = frame }]);
            if ((mash.Attributes.GetDouble("squeezeRel") < 1) != shouldPress
                || mash.Attributes.GetDouble("juiceableLitresLeft") != litres)
                throw new Exception($"Press failed for {litres} L of {code} at frame {frame}");
        }
        Console.WriteLine("PASS native oil press compression, liquid volume, piston travel and fruit isolation");
        var chunk = RoutingProxy.Make(typeof(IWorldChunk), (_, _) => null);
        var blocks = RoutingProxy.Make(typeof(IBlockAccessor), (m, _) => m.Name == "GetChunkAtBlockPos" ? chunk : null);
        ICoreAPI api = null!;
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (m, args) => m.Name switch {
            "get_Api" => api,
            "get_Side" => EnumAppSide.Server, "get_Config" => new TreeAttribute(), "get_BlockAccessor" => blocks,
            "GetItem" => new Item { Code = (AssetLocation)args![0]!, ItemId = 1, MaxStackSize = 64,
                NutritionProps = new() { Satiety = 1 }, CollectibleBehaviors = [] },
            _ => null });
        api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (m, _) => m.Name switch {
            "get_ModLoader" => RoutingProxy.Make(typeof(IModLoader), (_, _) => null),
            "get_ClassRegistry" => RoutingProxy.Make(typeof(IClassRegistryAPI), (_, _) => null),
            "get_World" => world, "get_Side" => EnumAppSide.Server, _ => null });
        var player = new EntityPlayer();
        var byPlayer = FixturePlayer.Make(player, null!);
        void Check(string code, float kg, string meat, float condition, int expected)
        {
            var json = JsonObject.FromJson($$$"""
                {"code":"harvestable","drops":[
                    {"type":"item","code":"{{{meat}}}","quantity":{"avg":1,"var":0}},
                    {"type":"item","code":"fat","quantity":{"avg":0,"var":0}}]}
                """);
            var props = new EntityProperties { Code = new(code), Weight = kg, Server = new([json], new()) };
            FoodCalibration.CalibrateAnimal(props, catalog);
            var animal = new EntityAgent { Api = api, World = world, Code = props.Code };
            typeof(Entity).GetProperty("Properties")!.SetValue(animal, props);
            var harvest = new EntityBehaviorHarvestable(animal);
            harvest.Initialize(props, props.Server.BehaviorsAsJsonObj[0]);
            harvest.AnimalWeight = condition;
            harvest.GenerateDrops(byPlayer);
            var stacks = harvest.Inventory.Where(slot => !slot.Empty).Select(slot => slot.Itemstack!).ToArray();
            if (stacks.Any(s => s.Collectible.Code.Path != meat || s.StackSize is < 1 or > 64)
                || stacks.Sum(s => s.StackSize) != expected)
                throw new Exception($"Incorrect harvest for {code} at {condition}: expected {expected} {meat}");
            if (expected == 0) return;
            harvest.Inventory[0].Itemstack = null;
            harvest.GenerateDrops(byPlayer);
            if (!harvest.Inventory[0].Empty) throw new Exception("Harvest regenerated meat after looting");
        }
        Check("game:chicken-hen", .8f, "poultry-raw", 0, 1);
        Check("game:chicken-hen", .8f, "poultry-raw", .25f, 1);
        Check("game:wolf-baby", 2, "bushmeat-raw", 0, 1);
        Check("game:hare-adult", 4, "redmeat-raw", .5f, 2);
        Check("game:deer-moose-adult-male", 650, "redmeat-raw", 1, 520);
        Check("other:chicken-hen", .8f, "poultry-raw", 0, 0);
        Console.WriteLine("PASS native harvest minimum, condition, stack splitting, repeat looting and mod isolation");
    }

    private static void BloodReserveBalance(FoodCatalog catalog)
    {
        ItemStack Stack(string code) => new(new Item { Code = new(code) });
        FoodProfile Profile(string code) => catalog.Find(Stack(code))!;
        double Iron(ItemStack stack, double quantity = 1) => catalog.Composition(stack, quantity).Nutrients[Seraph.Core.Framework.Nutrients.IndexOf("iron")];
        void Near(double a, double b) { if (Math.Abs(a-b) > 1e-7) throw new Exception($"Blood reserve budget {a} != {b}"); }
        var blood = Stack("butchering:bloodportion");
        blood.Item.Attributes = JsonObject.FromJson("""{"waterTightContainerProps":{"itemsPerLitre":100}}""");
        Near(Profile("butchering:bloodportion").MicroPer100G["ironMg"], 49.57);
        Near(Iron(blood, 20), 11.45067);
        Near(Iron(Stack("butchering:bloodbread-spelt-perfect")), 15.52067);
        Near(Iron(Stack("butchering:sausage-blackpudding-cooked")), 48.31893);
        Near(Iron(Stack("butchering:sausage-bloodsausage-cooked")), 33.12525333333333);
        foreach (var family in new[] { "bloodsausage", "blackpudding" })
        foreach (var prepared in new[] { "cooked", "smoked" })
            Near(Iron(Stack($"butchering:sausage-{family}-raw")), Iron(Stack($"butchering:sausage-{family}-{prepared}")));
        // Combining and splitting must preserve the calibrated yield without lowering
        // iron from ordinary ingredients, or applying the blood scale twice.
        var parts = new[] { (Profile("butchering:bloodportion"), 210d), (Profile("game:redmeat-raw"), 250d) };
        var composed = CraftedFoodNutrition.Combine("pemmican:pemmican-raw", parts, 4, "raw");
        var raw = Stack("pemmican:pemmican-raw");
        raw.Attributes.SetString(CraftedFoodNutrition.Key, JsonSerializer.Serialize(composed));
        Near(Iron(raw, 4), Iron(blood, 20) + Iron(Stack("game:redmeat-raw")));
        var dried = Stack("pemmican:pemmican-bar");
        CraftedFoodNutrition.Transfer(catalog, raw, dried);
        Near(Iron(dried), Iron(raw));
        foreach (var code in new[] { "game:vegetable-pumpkin", "game:fruit-mango", "game:vegetable-bellpepper",
            "game:egg-chicken-raw", "game:milkportion", "game:cheese-cheddar-1slice" })
            if (catalog.Composition(Stack(code), 1).Nutrients[Seraph.Core.Framework.Nutrients.IndexOf("a")] <= 0)
                throw new Exception("Non-carrot vitamin A source missing: " + code);
        if (FoodMicronutrients.ValidReserveScale(new Dictionary<string, double> { ["ironMg"] = double.NaN })
            || FoodMicronutrients.ValidReserveScale(new Dictionary<string, double> { ["ironMg"] = 2 }))
            throw new Exception("Invalid reserve multiplier accepted.");
        Console.WriteLine("PASS blood iron yield, mixed/split/dried portions and non-carrot vitamin A sources");
    }

    private sealed class MatchingIngredient(ItemStack stack, int quantity) : CraftingRecipeIngredient
    {
        public override bool SatisfiesAsIngredient(ItemStack inputStack, bool checkStackSize = true) => inputStack.Collectible == stack.Collectible;
        public override RecipeIngredientConsumeProperties GetConsumeProperties() => new() { Consume = true, Quantity = quantity };
        // Quantity is read by Capture in addition to ConsumeProperties.
        public MatchingIngredient WithQuantity() { Quantity = quantity; return this; }
    }
}
