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
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

internal static class FoodTooltipChecks
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private delegate void StripMealFn(IWorldAccessor world, ref string result);

    internal static void Run(string gamePath)
    {
        Assembly.Load("VintagestoryLib");
        TooltipText.InitializeMainThread();
        var originalLocale = Lang.CurrentLocale;
        var originalScale = RuntimeEnv.GUIScale;
        var savedLanguages = new[] { "en", "zh-cn" }.ToDictionary(k => k, k => Lang.AvailableLanguages.GetValueOrDefault(k));
        try
        {
            RuntimeEnv.GUIScale = 1f;
            var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (_, _) => null);
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
            foreach (var locale in new[] { "en", "zh-cn" })
            {
                var service = new TranslationService(locale, logger, null!, EnumLinebreakBehavior.AfterWord);
                service.PreLoad(Path.Combine(gamePath, "assets"));
                var entries = service.GetAllEntries();
                var modLang = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(Path.Combine(repoRoot, $"assets/vsslssmod/lang/{locale}.json")))!;
                foreach (var (key, value) in modLang) entries["vsslssmod:" + key] = value;
                Lang.AvailableLanguages[locale] = service;
            }
            Lang.ChangeLanguage("en");

            var catalog = JsonSerializer.Deserialize<FoodCatalog>(
                File.ReadAllText(Path.Combine(repoRoot, "assets/vsslssmod/config/foods.json")))!;
            var bridge = (SeraphClientBridge)RuntimeHelpers.GetUninitializedObject(typeof(SeraphClientBridge));
            typeof(SeraphClientBridge).GetProperty("Foods", All)!.SetValue(bridge, catalog);
            var mod = new SeraphModSystem();
            typeof(SeraphModSystem).GetProperty("ClientBridge")!.SetValue(mod, bridge);
            var loader = (IModLoader)RoutingProxy.Make(typeof(IModLoader), (m, _) => m.Name == "GetModSystem" ? mod : null);
            ICoreClientAPI api = null!;
            var world = (IClientWorldAccessor)RoutingProxy.Make(typeof(IClientWorldAccessor), (m, _) => m.Name switch
            {
                "get_Api" => api,
                "get_Side" => EnumAppSide.Client,
                "get_Player" => null,
                _ => null
            });
            api = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, _) => m.Name switch
            {
                "get_World" => world,
                "get_ModLoader" => loader,
                "get_Logger" => logger,
                _ => null
            });

            CheckStripBase(world, gamePath, repoRoot, logger);
            CheckStripMeal(world);
            CheckWrapLines();
            CheckFoodInfoBehavior(world, catalog);
            CheckAttachFoodInfo();
            Console.WriteLine("PASS food tooltip hotpath: StripBase/StripMeal locale caching, zero-strip skip, WrapLines edge cases, FoodInfoBehavior dynamic foods and AttachFoodInfo");
        }
        finally
        {
            foreach (var (locale, previous) in savedLanguages)
                if (previous is null) Lang.AvailableLanguages.Remove(locale);
                else Lang.AvailableLanguages[locale] = previous;
            Lang.ChangeLanguage(originalLocale);
            RuntimeEnv.GUIScale = originalScale;
        }
    }

    private static void CheckStripBase(IClientWorldAccessor world, string gamePath, string repoRoot, ILogger logger)
    {
        var stripBase = (Action<ItemSlot, StringBuilder, IWorldAccessor>)Delegate.CreateDelegate(
            typeof(Action<ItemSlot, StringBuilder, IWorldAccessor>),
            typeof(NativeFoodTooltips).GetMethod("StripBase", All)!);
        var slot = new DummySlot(new ItemStack(new Item { Code = new AssetLocation("game:fruit-redapple"), ItemId = 1 }));

        // Non-food description with CRLF: 0 lines stripped must leave StringBuilder untouched.
        var unchanged = "Burn temperature: 600°C\r\nBurn duration: 24s\r\n";
        var dsc = new StringBuilder(unchanged);
        stripBase(slot, dsc, world);
        Require(dsc.ToString() == unchanged, "StripBase rebuilt StringBuilder when 0 lines matched.");

        // Empty StringBuilder stays empty.
        var empty = new StringBuilder();
        stripBase(slot, empty, world);
        Require(empty.Length == 0, "StripBase modified empty StringBuilder.");

        // Verify solid & liquid stripping/HP replacement across both locales (cache invalidation on locale switch).
        foreach (var locale in new[] { "en", "zh-cn" })
        {
            Lang.ChangeLanguage(locale);
            var foodCat = Lang.Get("Food Category: {0}", Lang.Get("foodcategory-fruit"));
            var satOnly = Lang.Get("When eaten: {0} sat", "80");
            var satHp = Lang.Get("When eaten: {0} sat, {1} hp", "80", "+1.5");
            var liquidSat = Lang.Get("liquid-when-drunk-saturation", "50");
            var liquidHp = Lang.Get("liquid-when-drunk-saturation-hp", "50", "-2");

            var solidDsc = new StringBuilder($"Header\r\n{foodCat}\r\n{satOnly}\r\nFooter\r\n");
            stripBase(slot, solidDsc, world);
            Require(solidDsc.ToString() == "Header\nFooter\n", $"Solid sat-only strip failed in {locale}: {solidDsc}");

            var hpDsc = new StringBuilder($"Header\n{foodCat}\n{satHp}\nFooter");
            stripBase(slot, hpDsc, world);
            var expectedHp = Lang.Get("vsslssmod:food-native-health", "+1.5");
            Require(hpDsc.ToString() == $"Header\n{expectedHp}\nFooter", $"Solid sat+hp replace failed in {locale}: {hpDsc}");

            var liquidDsc = new StringBuilder($"{liquidSat}\n{liquidHp}\n");
            stripBase(slot, liquidDsc, world);
            var expectedLiquidHp = Lang.Get("vsslssmod:food-native-health", "-2");
            Require(liquidDsc.ToString() == $"{expectedLiquidHp}\n", $"Liquid strip/replace failed in {locale}: {liquidDsc}");

            // Stripping the final line without a trailing newline must not add a stray newline.
            var tailOnly = new StringBuilder($"Keep\n{foodCat}");
            stripBase(slot, tailOnly, world);
            Require(tailOnly.ToString() == "Keep", $"Trailing stripped line left stray newline in {locale}: {tailOnly}");

            // Leading blank line preserved when second line is stripped.
            var leadingBlank = new StringBuilder($"\n{foodCat}\n");
            stripBase(slot, leadingBlank, world);
            Require(leadingBlank.ToString() == "\n", $"Leading blank line lost in {locale}: {leadingBlank}");
        }

        // Replacing TranslationService under the same locale key must invalidate the cache.
        Lang.ChangeLanguage("en");
        var customEn = new TranslationService("en", logger, null!, EnumLinebreakBehavior.AfterWord);
        customEn.PreLoad(Path.Combine(gamePath, "assets"));
        foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(repoRoot, "assets/vsslssmod/lang/en.json")))!)
            customEn.GetAllEntries()["vsslssmod:" + key] = value;
        customEn.GetAllEntries()["When eaten: {0} sat"] = "Custom eaten {0} sat";
        var prevEn = Lang.AvailableLanguages["en"];
        try
        {
            Lang.AvailableLanguages["en"] = customEn;
            var customDsc = new StringBuilder("Keep\nCustom eaten 99 sat\n");
            stripBase(slot, customDsc, world);
            Require(customDsc.ToString() == "Keep\n", "Replacing TranslationService did not invalidate StripBase cache.");
        }
        finally { Lang.AvailableLanguages["en"] = prevEn; }

        // Worker thread must skip StripBase cleanly.
        var workerDsc = new StringBuilder(Lang.Get("When eaten: {0} sat", "80") + "\n");
        Task.Factory.StartNew(() => stripBase(slot, workerDsc, world),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
        Require(workerDsc.ToString().Contains("80", StringComparison.Ordinal), "StripBase ran on a worker thread.");
    }

    private static void CheckStripMeal(IClientWorldAccessor world)
    {
        var stripMeal = (StripMealFn)Delegate.CreateDelegate(
            typeof(StripMealFn),
            typeof(NativeFoodTooltips).GetMethod("StripMeal", All)!);

        foreach (var locale in new[] { "en", "zh-cn" })
        {
            Lang.ChangeLanguage(locale);
            var header = Lang.Get("Nutrition Facts");
            var grain = Lang.Get("nutrition-facts-line-satiety", Lang.Get("foodcategory-grain"), "120");
            var veg = Lang.Get("nutrition-facts-line-satiety", Lang.Get("foodcategory-vegetable"), "85.5");

            var noHp = $"{header}\r\n{grain}\r\n{veg}\r\n";
            stripMeal(world, ref noHp);
            Require(noHp == "", $"StripMeal did not clear header+satiety in {locale}: '{noHp}'");

            var withHp = $"{header}\r\n{grain}\r\nHealth: +2 hp\r\n";
            stripMeal(world, ref withHp);
            Require(withHp == "Health: +2 hp\n", $"StripMeal did not preserve health line in {locale}: '{withHp}'");
        }
    }

    private static void CheckWrapLines()
    {
        Require(TooltipText.Item("") == "", "Empty item text did not return empty.");

        // Exercise both stackalloc (<= 256 chars) and ArrayPool (> 256 chars) paths.
        var rich = "营养成分 · 每份物品\n宏量：<font color=\"#E8C670\">碳水(25.1 g)</font> · <font color=\"#E08C79\">蛋白(0.47 g)</font>\r\n" +
            "这是一段没有空格的中文营养提示文本用于验证连续汉字自动换行与标签保留，并且故意拉长长度以超过两百五十六字符的栈缓冲区阈值，" +
            "确保长文本池化缓冲路径与短文本路径同样完整保留全部字符、颜色标签、数字单位与换行边界。\r\n" +
            "SupercalifragilisticexpialidociousSupercalifragilisticexpialidocious 🍎🍌🍓";
        Require(rich.Length > 256, "Long wrap test case must exceed stackalloc threshold.");
        var wrapped = TooltipText.Item(rich);
        Require(!wrapped.Contains('\r'), "WrapLines retained CR characters.");
        Require(wrapped.Contains("<font color=\"#E8C670\">", StringComparison.Ordinal)
            && wrapped.Contains("</font>", StringComparison.Ordinal), "WrapLines corrupted inline VTML tags.");
        var strippedIn = Regex.Replace(Regex.Replace(rich, "<[^>]+>", ""), @"\s+", "");
        var strippedOut = Regex.Replace(Regex.Replace(wrapped, "<[^>]+>", ""), @"\s+", "");
        Require(strippedIn == strippedOut, "WrapLines lost or altered visible characters.");
        Require(wrapped.Contains('\n'), "Long CJK/oversized token text was not wrapped.");

        var target = new StringBuilder("Vanilla line\n\n");
        TooltipText.AppendItem(target, "  First   line \nSecond line  ");
        Require(target.ToString() == "Vanilla line\nFirst line\nSecond line\n", $"AppendItem formatting mismatch: '{target}'");
    }

    private static void CheckFoodInfoBehavior(IClientWorldAccessor world, FoodCatalog catalog)
    {
        Lang.ChangeLanguage("en");
        // Non-food collectible: fast-exit emits nothing.
        var stone = new Block { Code = new AssetLocation("game:cobblestone-granite"), BlockId = 10, CollectibleBehaviors = [] };
        var stoneBehavior = new FoodInfoBehavior(stone);
        var stoneDsc = new StringBuilder();
        stoneBehavior.GetHeldItemInfo(new DummySlot(new ItemStack(stone)), stoneDsc, world, false);
        Require(stoneDsc.Length == 0, "Non-food block emitted food tooltip text.");

        // Salt residue emits even on a non-food collectible carrying the salt attribute.
        var saltStack = new ItemStack(stone);
        saltStack.Attributes.SetDouble(SaltResidueBehavior.Key, 40);
        var saltDsc = new StringBuilder();
        stoneBehavior.GetHeldItemInfo(new DummySlot(saltStack), saltDsc, world, false);
        Require(saltDsc.ToString().Contains("40", StringComparison.Ordinal), "Salt residue line missing.");

        // Standard catalog food emits nutrition.
        var apple = new Item
        {
            Code = new AssetLocation("game:fruit-redapple"),
            ItemId = 11,
            CollectibleBehaviors = [],
            NutritionProps = new FoodNutritionProperties { FoodCategory = EnumFoodCategory.Fruit, Satiety = 80 }
        };
        var appleDsc = new StringBuilder();
        new FoodInfoBehavior(apple).GetHeldItemInfo(new DummySlot(new ItemStack(apple)), appleDsc, world, false);
        Require(appleDsc.ToString().Contains(Lang.Get("vsslssmod:food-title"), StringComparison.Ordinal), "Catalog apple missed food tooltip.");

        // Dynamic case 1: item with NutritionProps == null matched by server-synced catalog.Foods update.
        var serverItem = new Item { Code = new AssetLocation("addon:server-custom-food"), ItemId = 12, CollectibleBehaviors = [] };
        var serverBehavior = new FoodInfoBehavior(serverItem);
        var beforeSync = new StringBuilder();
        serverBehavior.GetHeldItemInfo(new DummySlot(new ItemStack(serverItem)), beforeSync, world, false);
        Require(beforeSync.Length == 0, "Unregistered non-food item emitted nutrition.");

        var originalFoods = catalog.Foods;
        try
        {
            catalog.Foods = [.. originalFoods, new FoodProfile
            {
                Codes = ["addon:server-custom-food"],
                PortionG = 100,
                EnergyKJPer100G = 800,
                Per100G = new() { ["carbohydrate"] = 30, ["protein"] = 10 }
            }];
            var afterSync = new StringBuilder();
            serverBehavior.GetHeldItemInfo(new DummySlot(new ItemStack(serverItem)), afterSync, world, false);
            Require(afterSync.ToString().Contains(Lang.Get("vsslssmod:food-title"), StringComparison.Ordinal),
                "Server-synced FoodCatalog update did not invalidate FoodInfoBehavior lookup index.");
        }
        finally { catalog.Foods = originalFoods; }

        var afterRestore = new StringBuilder();
        serverBehavior.GetHeldItemInfo(new DummySlot(new ItemStack(serverItem)), afterRestore, world, false);
        Require(afterRestore.Length == 0, "Restoring FoodCatalog.Foods left stale positive match in index.");

        // Dynamic case 2: item with NutritionProps == null carrying per-stack CraftedFoodNutrition metadata.
        var craftedItem = new Item { Code = new AssetLocation("addon:crafted-bar"), ItemId = 13, CollectibleBehaviors = [] };
        var craftedStack = new ItemStack(craftedItem);
        CraftedFoodNutrition.Write(craftedStack, new FoodProfile
        {
            Codes = ["addon:crafted-bar"],
            PortionG = 120,
            Per100G = new() { ["carbohydrate"] = 40, ["protein"] = 15, ["fat"] = 10 }
        });
        var craftedDsc = new StringBuilder();
        new FoodInfoBehavior(craftedItem).GetHeldItemInfo(new DummySlot(craftedStack), craftedDsc, world, false);
        Require(craftedDsc.ToString().Contains(Lang.Get("vsslssmod:food-title"), StringComparison.Ordinal),
            "Per-stack CraftedFoodNutrition item missed food tooltip.");

        // Dynamic case 3: subclass with static NutritionProps == null overriding GetNutritionProperties dynamically.
        var dynamicItem = new DynamicNutritionItem { Code = new AssetLocation("addon:dynamic-food"), ItemId = 14, CollectibleBehaviors = [] };
        var dynamicDsc = new StringBuilder();
        new FoodInfoBehavior(dynamicItem).GetHeldItemInfo(new DummySlot(new ItemStack(dynamicItem)), dynamicDsc, world, false);
        Require(dynamicDsc.ToString().Contains(Lang.Get("vsslssmod:food-title"), StringComparison.Ordinal),
            "Dynamic GetNutritionProperties override missed food tooltip.");
    }

    private static void CheckAttachFoodInfo()
    {
        var attach = typeof(SeraphModSystem).GetMethod("AttachFoodInfo", All)!;
        var attachItems = attach.MakeGenericMethod(typeof(Item));
        var attachBlocks = attach.MakeGenericMethod(typeof(Block));

        var nullBehItem = new Item { Code = new AssetLocation("game:test-null"), CollectibleBehaviors = null! };
        var emptyBehItem = new Item { Code = new AssetLocation("game:test-empty"), CollectibleBehaviors = [] };
        var noCodeItem = new Item { Code = null!, CollectibleBehaviors = [] };
        var existingBeh = new DummyBehavior(emptyBehItem);
        var withBehBlock = new Block { Code = new AssetLocation("game:test-block"), CollectibleBehaviors = [existingBeh] };

        attachItems.Invoke(null, [new List<Item> { nullBehItem, emptyBehItem, noCodeItem }]);
        attachBlocks.Invoke(null, [new List<Block> { withBehBlock }]);
        // Second pass must be idempotent.
        attachItems.Invoke(null, [new List<Item> { nullBehItem, emptyBehItem, noCodeItem }]);
        attachBlocks.Invoke(null, [new List<Block> { withBehBlock }]);

        Require(nullBehItem.CollectibleBehaviors.Length == 1 && nullBehItem.CollectibleBehaviors[0] is FoodInfoBehavior,
            "AttachFoodInfo failed on null CollectibleBehaviors.");
        Require(emptyBehItem.CollectibleBehaviors.Length == 1 && emptyBehItem.CollectibleBehaviors[0] is FoodInfoBehavior,
            "AttachFoodInfo failed or duplicated on empty CollectibleBehaviors.");
        Require(noCodeItem.CollectibleBehaviors.Length == 0, "AttachFoodInfo attached to collectible with null Code.");
        Require(withBehBlock.CollectibleBehaviors.Length == 2
            && ReferenceEquals(withBehBlock.CollectibleBehaviors[0], existingBeh)
            && withBehBlock.CollectibleBehaviors[1] is FoodInfoBehavior,
            "AttachFoodInfo did not preserve existing behaviors or duplicated FoodInfoBehavior.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class DynamicNutritionItem : Item
    {
        public override FoodNutritionProperties GetNutritionProperties(IWorldAccessor world, ItemStack itemstack, Entity forEntity)
            => new() { FoodCategory = EnumFoodCategory.Fruit, Satiety = 100 };
    }

    private sealed class DummyBehavior(CollectibleObject collObj) : CollectibleBehavior(collObj);
}
