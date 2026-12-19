using System.Collections;
using System.Reflection;
using Seraph;
using Seraph.Api;
using Seraph.Application;
using Seraph.Core.Framework;
using Seraph.Core.State;
using Seraph.Server;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

internal static class AddonApiChecks
{
    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    internal static void Run()
    {
        void Check(bool yes, string message) { if (!yes) throw new Exception(message); }
        void Reject(Action action, string message)
        { try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; } catch (InvalidDataException) { return; } throw new Exception(message); }
        void Near(double actual, double expected, string label) => Check(Math.Abs(actual - expected) < 1e-7, label + ": " + actual);
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> handler) => (T)RoutingProxy.Make(typeof(T), handler);
        var items = new Dictionary<string, Item>();
        ItemStack Item(string code, int count = 1)
        {
            if (!items.TryGetValue(code, out var item)) items[code] = item = new Item { Code = new(code), ItemId = items.Count + 1 };
            return new(item, count);
        }
        var output = Item("addon:pie", 2);
        var onion = Item("addon:onion");
        var flour = Item("addon:flour");
        var water = Item("addon:springwater", 100);
        water.Collectible.Attributes = JsonObject.FromJson("{\"watertightContainerProps\":{\"containable\":true,\"itemsPerLitre\":100}}");
        var customWater = Item("addon:mineralwater", 80);
        customWater.Collectible.Attributes = JsonObject.FromJson("{\"watertightContainerProps\":{\"containable\":true,\"itemsPerLitre\":80}}");
        var nativeWater = Item("game:waterportion", 100); nativeWater.Collectible.Attributes = water.Collectible.Attributes;
        var saltWater = Item("game:saltwaterportion", 100); saltWater.Collectible.Attributes = water.Collectible.Attributes;
        var hat = Item("addon:hat");
        hat.Collectible.Attributes = JsonObject.FromJson("{\"clothescategory\":\"Head\"}");
        var sourceBlock = new Block { Code = new("addon:waste"), BlockId = 1 };
        var bowl = new TestBowl { Code = new("addon:bowl"), BlockId = 2 };
        var pieBlock = new BlockPie { Code = new("addon:onionpie-perfect"), BlockId = 3 };
        Block[] blocks = [new Block { Code = new("game:air") }, sourceBlock, bowl, pieBlock];
        var mod = new SeraphModSystem();
        var recipes = new RecipeRegistrySystem();
        var loader = Proxy<IModLoader>((m, _) => m.Name == "GetModSystem"
            ? m.GetGenericArguments()[0] == typeof(RecipeRegistrySystem) ? recipes : mod : null);
        Action? runGame = null;
        var events = Proxy<IServerEventAPI>((m, a) => {
            if (m.Name == "ServerRunPhase" && (EnumServerRunPhase)a![0]! == EnumServerRunPhase.RunGame) runGame = (Action)a[1]!;
            return null;
        });
        ICoreServerAPI api = null!;
        var logs = 0;
        var world = Proxy<IServerWorldAccessor>((m, a) => m.Name switch {
            "get_Api" => api,
            "get_Calendar" => Proxy<IGameCalendar>((m, _) => m.Name == "get_TotalHours" ? 10d : null),
            "GetItem" => a![0] is int id ? items.Values.FirstOrDefault(i => i.ItemId == id) : items.GetValueOrDefault(a[0]!.ToString()!),
            "GetBlock" => a![0]!.ToString() == "addon:waste" ? sourceBlock : null,
            "get_Blocks" => blocks,
            _ => null
        });
        var logger = Proxy<ILogger>((_, _) => { logs++; return null; });
        api = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_Side" => EnumAppSide.Server, "get_Logger" => logger,
            "get_ModLoader" => loader, "get_Event" => events, _ => null
        });
        foreach (var collectible in new CollectibleObject[] { water.Collectible, customWater.Collectible, nativeWater.Collectible, saltWater.Collectible, bowl, pieBlock })
            typeof(CollectibleObject).GetField("api", Fields)!.SetValue(collectible, api);
        Reject(() => mod.GetFoodNutritionV1(onion), "Query before Start accepted.");
        typeof(SeraphModSystem).GetField("coreApi", Fields)!.SetValue(mod, api);
        typeof(SeraphModSystem).GetField("apiThread", Fields)!.SetValue(mod, Environment.CurrentManagedThreadId);
        var server = new ServerCoordinator(api);
        typeof(SeraphModSystem).GetField("server", Fields)!.SetValue(mod, server);
        typeof(ServerCoordinator).GetField("foods", Fields)!.SetValue(server, new FoodCatalog());
        FoodProfile Profile(string code, double mass, double waterG, double carb) => new() {
            Codes = [code], PortionG = mass, WaterGPer100G = waterG, Preparation = "raw",
            Per100G = new() { ["carbohydrate"] = carb }, MicroPer100G = new() { ["vitaminCMg"] = 10 }
        };
        var onionProfile = Profile("addon:onion", 100, 80, 10);
        mod.RegisterFoodV1(onionProfile);
        onionProfile.Per100G["carbohydrate"] = 99;
        mod.RegisterFoodV1(Profile("addon:flour", 100, 10, 70));
        Near(mod.GetFoodNutritionV1(onion).Nutrients.Single(n => n.Id == "carbohydrate").Amount, 10, "Registered profile alias escaped");
        Reject(() => mod.RegisterFoodV1(onionProfile), "Duplicate addon registration accepted.");
        var detached = mod.GetFoodProfileV1(onion)!; detached.Per100G["carbohydrate"] = 50;
        Near(mod.GetFoodProfileV1(onion)!.Per100G["carbohydrate"], 10, "Read profile modified catalog");
        Reject(() => mod.GetFoodNutritionV1(onion, litres: true), "Solid food accepted litres.");
        var badLiquid = Item("addon:badliquid");
        badLiquid.Collectible.Attributes = JsonObject.FromJson("{\"watertightContainerProps\":{\"itemsPerLitre\":0}}");
        Reject(() => mod.GetFoodNutritionV1(badLiquid, litres: true), "Invalid liquid units accepted.");
        var liquidProfile = Profile("addon:springwater", 10, 80, 10);
        mod.RegisterFoodV1(liquidProfile);
        Near(mod.GetFoodNutritionV1(water, litres: true).MassG, 1000, "Liquid litre query");
        Near(mod.GetFoodNutritionV1(water).MassG, 10, "Liquid portion query");

        var slab = Item("rusticcookery:meatslab-redmeat-cooked");
        mod.RegisterFoodV1(Profile(slab.Collectible.Code.ToString(), 600, 60, 20));
        foreach (var pieces in new[] { 6, 3, 1 })
        {
            slab.Attributes.SetInt("pieces", pieces);
            var slabDose = mod.GetFoodNutritionV1(slab);
            var processed = mod.ComposeFoodV1(Item("addon:cut-slab", 2), [new(slab, 1)], new(pieces * 80, true));
            Near(slabDose.MassG, pieces * 100, "Partial slab intake mass");
            Near(processed.PortionG * 2, pieces * 80, "Partial slab output mass");
            Near(processed.WaterGPer100G * processed.PortionG * 2 / 100, pieces * 40, "Partial slab retained water");
            Near(processed.Per100G["carbohydrate"] * processed.PortionG * 2 / 100,
                slabDose.Nutrients.Single(n => n.Id == "carbohydrate").Amount, "Partial slab macro conservation");
            Near(processed.MicroPer100G["vitaminCMg"] * processed.PortionG * 2 / 100, pieces * 5, "Partial slab physical micro retention");
        }
        slab.Attributes.RemoveAttribute("pieces");
        Near(mod.ComposeFoodV1(Item("addon:whole-slab"), [new(slab, 1)]).PortionG, 600, "Default whole slab mass");
        foreach (var pieces in new[] { 0, 7 })
        {
            slab.Attributes.SetInt("pieces", pieces);
            Reject(() => mod.ComposeFoodV1(output, [new(slab, 1)]), "Invalid slab processing accepted.");
            Reject(() => mod.GetFoodNutritionV1(slab), "Invalid slab intake accepted.");
        }

        var pie = new ItemStack(pieBlock);
        pieBlock.SetContents(pie, [onion, flour]);
        pie.Attributes.SetInt("pieSize", 4);
        var wholePie = mod.GetMealNutritionV1(pie);
        Near(wholePie.MassG, 200, "Whole pie without quantityServings");
        Check(wholePie.Code == pieBlock.Code.ToString(), "Meal query returned ingredient code.");
        pie.Attributes.SetInt("pieSize", 1);
        Near(mod.GetMealNutritionV1(pie, .25).MassG, 50, "One slice serving units");
        Reject(() => mod.GetMealNutritionV1(pie), "Slice accepted whole-pie serving.");
        foreach (var available in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
        {
            pie.Attributes.SetFloat("quantityServings", available);
            Reject(() => mod.GetMealNutritionV1(pie, .25), "Invalid explicit pie servings used fallback.");
        }
        pie.Attributes.SetFloat("quantityServings", .5f);
        Near(mod.GetMealNutritionV1(pie, .5).MassG, 100, "Explicit pie servings ignored");
        var ingredients = new[] { new FoodIngredientV1(onion, 1), new FoodIngredientV1(flour, 1) };
        var baked = mod.ComposeFoodV1(output, ingredients, new(150, true));
        Near(baked.PortionG, 75, "Output count");
        Near(baked.WaterGPer100G * baked.PortionG * 2 / 100, 40, "Drying water conservation");
        Near(baked.Per100G["carbohydrate"] * baked.PortionG * 2 / 100, 80, "Drying nutrient conservation");
        Near(baked.MicroPer100G["vitaminCMg"] * baked.PortionG * 2 / 100, 10, "First heat vitamin retention");
        Check(!baked.MicroPer100G.ContainsKey("ironMg"), "Unknown micronutrient converted to known zero.");
        mod.SetFoodIngredientsV1(output, ingredients, new(150, true));
        Check(CraftedFoodNutrition.Read(output) is not null, "Partial micronutrient composition was lost.");
        var queried = mod.GetFoodNutritionV1(output, 2);
        Near(queried.MassG, 150, "Stored output mass");
        Check(!queried.Nutrients.Single(n => n.Id == "iron").Known, "Query invented known iron.");
        var reheat = mod.ComposeFoodV1(Item("addon:reheated", 2), [new(output, 2)], new(150, true));
        Near(reheat.MicroPer100G["vitaminCMg"], baked.MicroPer100G["vitaminCMg"], "Reheat applied loss twice");
        var cut = mod.ComposeFoodV1(Item("addon:cut", 4), [new(output, 2)]);
        Check(cut.Preparation == "cooked", "Cutting reset cooked preparation.");
        var rawScaled = Profile("addon:raw-scaled", 100, 80, 10); rawScaled.MicroReserveScale["vitaminCMg"] = .1;
        var cookedScaled = Profile("addon:cooked-scaled", 100, 80, 10); cookedScaled.Preparation = "cooked";
        mod.RegisterFoodV1(rawScaled); mod.RegisterFoodV1(cookedScaled);
        var mixed = mod.ComposeFoodV1(output, [new(Item("addon:raw-scaled"), 1), new(Item("addon:cooked-scaled"), 1)], new(Heat: true));
        Near(mixed.MicroPer100G["vitaminCMg"] * 2 * mixed.MicroReserveScale["vitaminCMg"], 10.5,
            "Mixed reserve yield was weighted before heat retention");
        Reject(() => mod.ComposeFoodV1(output, ingredients, new(50, true)), "Destroyed dry mass silently.");
        Reject(() => mod.ComposeFoodV1(output, [new(Item("addon:unknown"), 1)]), "Unknown ingredient silently omitted.");
        var original = output.Attributes.ToJsonToken().ToString();
        Reject(() => mod.SetFoodIngredientsV1(output, ingredients, new(double.NaN)), "NaN processing accepted.");
        Check(output.Attributes.ToJsonToken().ToString() == original, "Rejected process changed metadata.");
        Reject(() => mod.RegisterFoodV1(Profile("addon:bad", double.NaN, 50, 10)), "NaN food registration accepted.");
        Check(!mod.GetNutrientsV1().Any(n => n.Id is "d" or "k"), "Reserved nutrients exposed as active.");

        var defaults = new WaterBatch { VolumeL = 1, Source = "spring", EntericHazardPerL = .02, PathogensPerL = new Dictionary<string,double> { ["giardia"] = .1 } };
        mod.RegisterWaterV1("addon:springwater", defaults);
        mod.RegisterWaterV1("addon:mineralwater", defaults with { SaltGramsPerL = 10 });
        ((Dictionary<string, double>)defaults.PathogensPerL)["giardia"] = 99;
        mod.RegisterClothingV1("addon:hat", new(.4, .7));
        mod.RegisterPollutionSourceV1("addon:waste", new(new(2, 0, 0, 0, 0), new Dictionary<string,double> { ["giardia"] = .2 }));
        mod.RegisterEnvironmentV1("addon:a-heat", (_, e) => e with { AirTemperatureC = 35 });
        mod.RegisterEnvironmentV1("addon:b-invalid", (_, e) => e with { AirTemperatureC = double.NaN });
        mod.RegisterEnvironmentV1("addon:c-shade", (_, e) => e with { AbsorbedSolarPowerW = 0 });
        mod.RegisterEnvironmentV1("addon:d-pollution", (_, e) => e with { AirPollution = .2 });
        var observed = new List<(string Code, double Delta)>();
        var env = mod.ApplyAddonEnvironment(null!, new EnvironmentSample(), (code, before, after) => observed.Add((code, after.AirPollution - before.AirPollution)));
        Check(!observed.Any(p => p.Code == "addon:b-invalid") && observed.Last() == ("addon:d-pollution", .2),
            "Pollution attribution included a rejected provider or lost its accepted change.");
        Near(env.AirTemperatureC, 35, "Environment provider order/isolation");
        Near(env.AbsorbedSolarPowerW, 0, "Later provider did not run");
        var logCount = logs;
        mod.ApplyAddonEnvironment(null!, new EnvironmentSample());
        Check(logs == logCount, "Broken provider kept spamming logs.");
        typeof(SeraphModSystem).GetMethod("FinalizeAddonRegistrations", Fields)!.Invoke(mod, [api]);
        mod.RegisterFoodV1(Profile("addon:server-start", 100, 50, 20));
        Near(mod.GetFoodNutritionV1(Item("addon:server-start")).MassG, 100, "StartServerSide registration missing from catalog");
        Reject(() => mod.RegisterWaterV1("addon:latewater", defaults), "Water registration after asset finalization accepted.");
        Check(runGame is not null, "Server registration closing phase missing.");
        runGame!();
        Reject(() => mod.RegisterFoodV1(Profile("addon:late", 100, 50, 20)), "Runtime food registration accepted.");
        Check(WaterQuality.IsWater(water), "Registered water not recognized by native bridge.");
        Near(mod.ReadWaterV1(water)!.VolumeL, 1, "Registered water physical volume");
        Near(mod.ReadWaterV1(water)!.PathogensPerL["giardia"], .1, "Water registration alias escaped");
        var waterHalf = water.Clone(); waterHalf.StackSize = 50;
        Near(mod.ReadWaterV1(waterHalf)!.VolumeL, .5, "Split liquid volume");
        // A custom tank plans in its own whole units and commits the two inventories itself.
        Check(mod.TryPrepareWaterTransferV1(null, customWater, 100, 120, out var stored, out var moved)
            && moved == 80 && stored.StackSize == 80 && stored.Collectible == customWater.Collectible,
            "Custom reservoir first pour did not respect source units.");
        var clean = customWater.Clone();
        mod.WriteWaterV1(clean, new WaterBatch { VolumeL = 1, TemperatureC = 45, EntericHazardPerL = 0 });
        Check(mod.TryPrepareWaterTransferV1(stored, clean, 80, 120, out var mixedWater, out moved)
            && moved == 40 && mixedWater.StackSize == 120, "Partial custom pour lost capacity.");
        var mixture = mod.ReadWaterV1(mixedWater!)!;
        Near(mixture.VolumeL, 1.5, "80-unit water volume");
        Near(mixture.SaltGramsPerL, 20d / 3, "Partial pour salt");
        Near(mixture.TemperatureC, 25, "Partial pour temperature");
        Near(mixture.PathogensPerL["giardia"], .2 / 3, "Partial pour pathogens");
        Check(stored!.StackSize == 80 && clean.StackSize == 80 && customWater.StackSize == 80
            && !WaterMetadata.HasTag(customWater), "Transfer planning mutated an input.");
        Near(mod.ReadWaterV1(stored)!.SaltGramsPerL, 10, "Transfer planning changed existing quality");
        void Blocked(ItemStack? before, ItemStack input, int request = 80, int capacity = 120)
        {
            Check(!mod.TryPrepareWaterTransferV1(before, input, request, capacity, out var result, out var amount)
                && result is null && amount == 0, "Rejected transfer produced water.");
        }
        Blocked(mixedWater, clean);
        Blocked(stored, stored);
        Blocked(stored, water);
        Blocked(water, nativeWater);
        Blocked(null, flour);
        Blocked(null, clean, -1);
        Blocked(null, clean, 80, 0);
        var invalid = clean.Clone();
        invalid.Attributes.SetString(WaterMetadata.Key, "broken");
        Blocked(stored, invalid);
        Blocked(invalid, clean);
        var other = clean.Clone();
        other.Attributes.SetString("other:identity", "separate");
        Blocked(stored, other);
        Reject(() => mod.TryPrepareWaterTransferV1(null, clean, 1, 1, out _, out _, double.NaN), "Invalid ambient accepted.");
        using (var transfer = new NativeWaterTransfer(api))
        {
            transfer.RegisterBlocks();
            var held = new ItemStack(bowl);
            Check(bowl.TryPutLiquid(held, customWater, .25f) == 20, "Registered water first pour failed.");
            Check(bowl.TryPutLiquid(held, customWater, .25f) == 20, "Registered water second pour failed.");
            var content = bowl.GetContent(held)!;
            Check(content.Collectible == customWater.Collectible && content.StackSize == 40, "Custom water identity/units changed.");
            Near(mod.ReadWaterV1(content)!.VolumeL, .5, "Custom water pour volume");
            Near(mod.ReadWaterV1(content)!.SaltGramsPerL, 10, "Custom water salinity");
            var drawn = bowl.TryTakeLiquid(held, .25f);
            Check(drawn.StackSize == 20 && bowl.TryPutLiquid(held, drawn, .25f) == 20, "Custom water draw/pour-back failed.");
            Check(bowl.TryPutLiquid(held, nativeWater, .25f) == 0, "Incompatible water identities merged.");
            held = new ItemStack(bowl);
            Check(bowl.TryPutLiquid(held, water, .25f) == 25
                && bowl.TryPutLiquid(held, water, .25f) == 25
                && bowl.GetContent(held)!.Collectible == water.Collectible, "100-unit addon water became vanilla water.");
            Check(bowl.TryPutLiquid(held, nativeWater, .25f) == 0, "Same-unit custom/native identities merged.");
            held = new ItemStack(bowl);
            WaterMetadata.WriteAt(world, saltWater, new WaterBatch { SaltGramsPerL = 20 });
            Check(bowl.TryPutLiquid(held, nativeWater, .25f) == 25
                && bowl.TryPutLiquid(held, saltWater, .25f) == 25, "Native fresh/salt mixing regressed.");
            Check(bowl.GetContent(held)!.Collectible == saltWater.Collectible, "Native salinity identity conversion lost.");
            Near(mod.ReadWaterV1(bowl.GetContent(held)!)!.SaltGramsPerL, 10, "Native salt mixing conservation");
        }
        Near(MicroclimateAdapter.Clothing([new DummySlot(hat)], new()).Clo, .4, "Registered clothing ignored");
        Near(MicroclimateAdapter.HeadgearShade([new DummySlot(hat)], new()), .7, "Registered shade ignored");
        Near(MicroclimateAdapter.Clothing([new DummySlot(hat)], new() { ClothingCloByCode = new() { ["addon:hat"] = .9 } }).Clo, .9, "Server clothing override lost");
        var pollution = new ChunkPollutionStore(apiWithEvents(), () => new());
        var source = typeof(ChunkPollutionStore).GetMethod("SourceFor", Fields)!.Invoke(pollution, [sourceBlock.Id])!;
        Check(source.GetType().GetProperty("Addon")!.GetValue(source) is PollutionSourceV1 registered
            && registered.Pathogens["giardia"] == .2, "Registered source omitted by pollution scan classification.");
        ICoreServerAPI apiWithEvents() => Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_Logger" => logger,
            "get_Event" => Proxy<IServerEventAPI>((method, _) => method.Name == "RegisterGameTickListener" ? 1L : null), _ => null
        });

        var receipts = new ApiReceipts();
        Check(receipts.Accept(new("addon:eat", 1)) && !receipts.Accept(new("addon:eat", 1))
            && receipts.Accept(new("addon:eat", 3)) && !receipts.Accept(new("addon:eat", 2)), "Replay protection failed.");
        Reject(() => receipts.Accept(new("bad", 1)), "Unnamespaced receipt accepted.");
        var frame = FrameworkState.Create("api-copy");
        var detachedState = ApiData.Copy(new PlayerStateV1("api-copy", "epoch", 1, "survival", true,
            BodyProfile.Default, BodyState.Create(), frame, new(), env));
        detachedState.Physiology.Nutrition.Pending[0] = 123;
        Check(frame.Nutrition.Pending[0] != 123 && detachedState.Physiology.Validate() is null, "Player state snapshot aliases live state.");
        var offThreadRejected = Task.Run(() => { try { mod.GetFoodProfileV1(onion); return false; } catch (InvalidOperationException) { return true; } }).Result;
        Check(offThreadRejected, "Worker-thread API call accepted.");
        typeof(SeraphModSystem).GetField("coreApi", Fields)!.SetValue(mod,
            Proxy<ICoreAPI>((m, _) => m.Name == "get_Side" ? EnumAppSide.Client : null));
        Reject(() => mod.SetFoodCompositionV1(output, baked), "Client wrote authoritative metadata.");
        RegistrationLifecycle();
        Runtime();
        Console.WriteLine("PASS addon API: real public registration/query/processing, conservation, missing data, metadata, water, clothing, pollution, environment failure isolation, receipts, snapshots, lifecycle and side/thread guards");
    }
    private sealed class TestBowl : BlockLiquidContainerTopOpened { public override float CapacityLitres => 1; }
    private static void RegistrationLifecycle()
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> handler) => (T)RoutingProxy.Make(typeof(T), handler);
        Action? runGame = null;
        var events = Proxy<IServerEventAPI>((m, a) => {
            if (m.Name == "ServerRunPhase") runGame = (Action)a![1]!;
            return null;
        });
        var api = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_Side" => EnumAppSide.Server, "get_Event" => events, _ => null
        });
        var mod = new SeraphModSystem();
        typeof(SeraphModSystem).GetField("coreApi", Fields)!.SetValue(mod, api);
        typeof(SeraphModSystem).GetField("apiThread", Fields)!.SetValue(mod, Environment.CurrentManagedThreadId);
        var early = new ItemStack(new Item { Code = new("addon:early"), ItemId = 800 });
        mod.RegisterFoodV1(new() { Codes = ["addon:early"], PortionG = 25 });
        typeof(SeraphModSystem).GetMethod("FinalizeAddonRegistrations", Fields)!.Invoke(mod, [api]);
        var server = new ServerCoordinator(api);
        typeof(ServerCoordinator).GetField("foods", Fields)!.SetValue(server, new FoodCatalog());
        mod.ApplyFoodRegistrations(server);
        typeof(SeraphModSystem).GetField("server", Fields)!.SetValue(mod, server);
        mod.RegisterFoodV1(new() { Codes = ["addon:server-start"], PortionG = 50 });
        if (mod.GetFoodNutritionV1(early).MassG != 25 || mod.GetFoodProfileV1(
            new ItemStack(new Item { Code = new("addon:server-start"), ItemId = 801 }))?.PortionG != 50)
            throw new Exception("Start -> AssetsFinalize -> StartServerSide registration failed.");
        runGame!();
        try { mod.RegisterFoodV1(new() { Codes = ["addon:runtime"], PortionG = 50 }); }
        catch (InvalidOperationException) { return; }
        throw new Exception("RunGame failed to freeze food registrations.");
    }
    private static void Runtime()
    {
        void Check(bool yes, string message) { if (!yes) throw new Exception(message); }
        void Reject(Action action, string message)
        { try { action(); } catch (ArgumentException) { return; } throw new Exception(message); }
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> handler) => (T)RoutingProxy.Make(typeof(T), handler);
        var entity = new EntityPlayer { Alive = true };
        var player = FixturePlayer.Make(entity, Proxy<IPlayerInventoryManager>((_, _) => null));
        entity.WatchedAttributes.SetString("playerUID", player.PlayerUID);
        player.WorldData = Proxy<IWorldPlayerData>((m, _) => m.Name == "get_CurrentGameMode" ? EnumGameMode.Survival : null);
        long now = 10000;
        var breadItem = new Item { Code = new("addon:bread"), ItemId = 901 };
        var recipes = new RecipeRegistrySystem();
        var loader = Proxy<IModLoader>((m, _) => m.Name == "GetModSystem" ? recipes : null);
        ICoreServerAPI api = null!;
        var world = Proxy<IServerWorldAccessor>((m, _) => m.Name switch {
            "get_ElapsedMilliseconds" => now, "get_Api" => api, "PlayerByUid" => player,
            "GetItem" => breadItem,
            "get_Calendar" => Proxy<IGameCalendar>((m, _) => m.Name == "get_TotalHours" ? 10d : null), _ => null
        });
        entity.World = world;
        var saveType = typeof(IWorldManagerAPI).GetProperty("SaveGame")!.PropertyType;
        var save = RoutingProxy.Make(saveType, (m, _) => m.Name == "get_SavegameIdentifier" ? "addon-world" : null);
        var manager = Proxy<IWorldManagerAPI>((m, _) => m.Name == "get_SaveGame" ? save : null);
        api = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_WorldManager" => manager, "get_Side" => EnumAppSide.Server,
            "get_Logger" => Proxy<ILogger>((_, _) => null), "get_ModLoader" => loader, _ => null
        });
        var coordinator = new ServerCoordinator(api);
        var sessionType = typeof(ServerCoordinator).GetNestedType("Session", BindingFlags.NonPublic)!;
        var session = Activator.CreateInstance(sessionType, Fields, null, [player], null)!;
        ((IDictionary)typeof(ServerCoordinator).GetField("sessions", Fields)!.GetValue(coordinator)!).Add(player.PlayerUID, session);
        T State<T>(string name) => (T)sessionType.GetProperty(name)!.GetValue(session)!;
        void Set(string name, object value) => sessionType.GetProperty(name)!.SetValue(session, value);
        var mod = new SeraphModSystem();
        typeof(SeraphModSystem).GetField("coreApi", Fields)!.SetValue(mod, api);
        typeof(SeraphModSystem).GetField("apiThread", Fields)!.SetValue(mod, Environment.CurrentManagedThreadId);
        typeof(SeraphModSystem).GetField("server", Fields)!.SetValue(mod, coordinator);
        var foodsPath = Path.Combine(AppContext.BaseDirectory, "../../../../../assets/vsslssmod/config/foods.json");
        var catalog = System.Text.Json.JsonSerializer.Deserialize<FoodCatalog>(File.ReadAllText(foodsPath))!;
        typeof(ServerCoordinator).GetField("foods", Fields)!.SetValue(coordinator, catalog);
        mod.RegisterFoodV1(new() { Codes = ["addon:bread"], PortionG = 50, WaterGPer100G = 30,
            Per100G = new() { ["carbohydrate"] = 50 }, Preparation = "cooked" });
        var food = new ItemStack(breadItem);
        Check(mod.GetFoodCapacityV1(player, food) == 1, "Normal custom meal rejected by capacity.");
        var mass = State<FrameworkState>("Framework").Nutrition.GutMassG;
        var beforeInvalid = State<FrameworkState>("Framework");
        Reject(() => mod.GetFoodCapacityV1(player, food, litres: true), "Capacity accepted solid litres.");
        Reject(() => mod.RecordFoodIntakeV1(player, new("addon:food", 1), food, litres: true), "Intake accepted solid litres.");
        Reject(() => mod.GetFoodCapacityV1(player, food, litres: true, meal: true), "Capacity accepted meal litre flags.");
        Reject(() => mod.RecordFoodIntakeV1(player, new("addon:food", 1), food, litres: true, meal: true), "Intake accepted meal litre flags.");
        Check(ReferenceEquals(beforeInvalid, State<FrameworkState>("Framework")), "Invalid food units mutated physiology.");
        Check(mod.RecordFoodIntakeV1(player, new("addon:food", 1), food).Success, "Custom food receipt failed.");
        Check(State<FrameworkState>("Framework").Nutrition.GutMassG == mass + 50, "Custom food dose incorrect.");
        Check(!mod.RecordFoodIntakeV1(player, new("addon:food", 1), food).Success
            && State<FrameworkState>("Framework").Nutrition.GutMassG == mass + 50, "Custom food replay credited twice.");
        var mealBlock = new BlockMeal { Code = new("addon:breadmeal"), BlockId = 902 };
        var meal = new ItemStack(mealBlock);
        mealBlock.SetContents(meal, [food]);
        meal.Attributes.SetFloat("quantityServings", 1);
        Check(mod.GetMealNutritionV1(meal).Code == "addon:breadmeal", "Ordinary meal query returned ingredient identity.");
        Check(mod.RecordFoodIntakeV1(player, new("addon:meal", 1), meal, meal: true).Success
            && State<FrameworkState>("Framework").Nutrition.LastFood == "addon:breadmeal", "Ordinary meal intake lost dish identity.");
        var retained = new TreeAttribute();
        retained.SetString("Format", "seraph.release.meal-ingredients"); retained.SetInt("Version", 1);
        retained.SetDouble("ServingUnits", .5);
        meal.Attributes[RusticFoodBridge.Key] = retained;
        meal.Attributes.SetFloat("quantityServings", .5f);
        Check(mod.GetMealNutritionV1(meal, .5).Code == "addon:breadmeal", "Scaled Rustic meal query returned ingredient identity.");
        var beforeMealMass = State<FrameworkState>("Framework").Nutrition.GutMassG;
        Check(mod.RecordFoodIntakeV1(player, new("addon:meal", 2), meal, .5, meal: true).Success
            && State<FrameworkState>("Framework").Nutrition.LastFood == "addon:breadmeal"
            && State<FrameworkState>("Framework").Nutrition.GutMassG == beforeMealMass + 50, "Scaled meal intake identity/mass incorrect.");
        var beforeDrinks = State<FrameworkState>("Framework");
        var bodyBefore = State<BodyState>("State");
        var sequence = 0;
        foreach (var code in new[] { "game:spiritportion-apple", "game:ciderportion-apple", "game:ciderportion-rye",
            "game:ciderportion-rice", "pemmican:medbrew-fine" })
        {
            var drink = new ItemStack(new Item { Code = new(code), ItemId = 903,
                Attributes = JsonObject.FromJson("""{"waterTightContainerProps":{"itemsPerLitre":100}}""") });
            var litre = catalog.Composition(drink, 1, litres: true);
            for (var i = 0; i < 4; i++)
                Check(mod.RecordFoodIntakeV1(player, new("addon:drink", ++sequence), drink, .25, litres: true).Success,
                    "Drink intake failed: " + code);
            var after = State<FrameworkState>("Framework");
            var water = State<BodyState>("State").GutWaterL;
            Check(litre.AlcoholG > 0 && Math.Abs(after.Blood.WasteMl - beforeDrinks.Blood.WasteMl - litre.AlcoholG) < 1e-8
                && Math.Abs(after.Nutrition.TotalFoodG - beforeDrinks.Nutrition.TotalFoodG - litre.MassG) < 1e-8,
                "Alcohol load or consumed drink mass changed: " + code);
            var added = after.Nutrition.ContentsMassG(water) - beforeDrinks.Nutrition.ContentsMassG(bodyBefore.GutWaterL);
            Check(Math.Abs(water - bodyBefore.GutWaterL - litre.WaterL) < 1e-8
                && Math.Abs(added - (litre.MassG - litre.AlcoholG)) < 1e-8, "Incorrect stomach occupancy: " + code);
            var profile = BodyProfile.Default;
            var body = State<BodyState>("State") with { BodyWaterL = profile.ReferenceBodyWaterL - 2 };
            var digested = DietaryMetabolism.Digest(after.Nutrition, body, profile, 36 * 3600, 1, 5000);
            Check(digested.Nutrition.ContentsMassG(water - digested.WaterL) < .1, "Stomach failed to empty: " + code);
            Set("Framework", beforeDrinks);
            Set("State", bodyBefore);
        }
        Set("State", State<BodyState>("State") with { GutWaterL = BodyProfile.Default.MaximumGutWaterL });
        Check(mod.GetFoodCapacityV1(player, food) == 0 && !mod.RecordFoodIntakeV1(player, new("addon:food", 2), food).Success,
            "Full player accepted custom intake.");
        Set("State", BodyState.Create());
        var bath = new WaterBatch { VolumeL = 1, TemperatureC = 20, Unverified = false, Source = "spring" };
        var stored = 1d; var takes = 0; var restores = 0;
        bool Take(double amount) { takes++; stored -= amount; return true; }
        void Restore() { restores++; stored = 1; }
        var oldFrame = State<FrameworkState>("Framework"); var oldBody = State<BodyState>("State");
        player.FailSave = true;
        try { mod.TryDrinkWaterV1(player, new("addon:water", 1), bath, .25, Take, Restore); throw new Exception("Checkpoint failure accepted."); }
        catch (InvalidOperationException) { }
        Check(stored == 1 && restores == 1 && ReferenceEquals(State<FrameworkState>("Framework"), oldFrame)
            && ReferenceEquals(State<BodyState>("State"), oldBody), "Custom water rollback failed.");
        player.FailSave = false;
        Check(mod.TryDrinkWaterV1(player, new("addon:water", 2), bath, .25, Take, Restore).Success
            && stored == .75 && State<BodyState>("State").GutWaterL == oldBody.GutWaterL + .25, "Custom water transaction failed.");
        var calls = takes;
        Check(!mod.TryDrinkWaterV1(player, new("addon:water", 2), bath, .25, Take, Restore).Success && takes == calls,
            "Water replay invoked consumption callback.");
        Check(!mod.TryDrinkWaterV1(player, new("addon:water", 3), bath, .25, Take, Restore).Success && takes == calls,
            "Water cooldown consumed inventory.");
        now += 4000;
        Check(mod.RecordExposureV1(player, new("addon:exposure", 1), ExposureRoute.Ingestion,
            new Dictionary<string,double> { ["giardia"] = .02 }).Success, "Custom exposure rejected.");
        var afterExposure = State<FrameworkState>("Framework");
        Check(!mod.RecordExposureV1(player, new("addon:exposure", 1), ExposureRoute.Ingestion,
            new Dictionary<string,double> { ["giardia"] = .02 }).Success && ReferenceEquals(State<FrameworkState>("Framework"), afterExposure),
            "Exposure replay changed physiology.");
        Set("Deceased", true);
        Check(!mod.RecordFoodIntakeV1(player, new("addon:food", 3), food).Success
            && !mod.TryDrinkWaterV1(player, new("addon:water", 4), bath, .25, Take, Restore).Success,
            "Dead player accepted intake.");
        Check(mod.GetPlayerStateV1(player) is { }, "Detached player query failed.");
    }
}
