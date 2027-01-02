using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Cairo;
using Path = System.IO.Path;
using Seraph.Client;
using Seraph.Server;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

internal static class NutritionHandbookChecks
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private sealed class AddonFilling : Item
    {
        public override List<ItemStack> GetHandBookStacks(ICoreClientAPI capi)
        {
            var plain = new ItemStack(this);
            var seasoned = plain.Clone();
            seasoned.Attributes.SetBool("seasoned", true);
            return [plain, seasoned, plain.Clone()];
        }
    }
    private sealed class InedibleItem : Item
    {
        public override FoodNutritionProperties? GetNutritionProperties(IWorldAccessor? world, ItemStack? stack,
            Vintagestory.API.Common.Entities.Entity? entity) => null;
    }
    private sealed class DrinkingVessel : BlockLiquidContainerBase { }
    private static ModSystem LoadPinyin(string archive, ICoreClientAPI api)
    {
        using var zip = ZipFile.OpenRead(archive);
        Assembly Load(string dll)
        {
            using var stream = zip.GetEntry(dll)!.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            bytes.Position = 0;
            return AssemblyLoadContext.Default.LoadFromStream(bytes);
        }
        Load("ZeroPinyin.dll");
        var type = Load("PinyinSearch.dll").GetType("PinyinSearch.PinyinSearchModSystem", true)!;
        var system = (ModSystem)Activator.CreateInstance(type)!;
        system.StartPre(api);
        return system;
    }

    internal static void Run(string nativeGame, string? pinyinArchive = null)
    {
        Require(!FoodKnowledgeCompatibility.ShouldList(survival: true, known: false),
            "Foragers Gamble unidentified food must stay out of the nutrition handbook.");
        Require(FoodKnowledgeCompatibility.ShouldList(survival: true, known: true)
            && FoodKnowledgeCompatibility.ShouldList(survival: true, known: null)
            && FoodKnowledgeCompatibility.ShouldList(survival: false, known: false),
            "Known food, absent optional compatibility, or non-survival mode was hidden.");
        System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Context).Assembly, (name, _, _) =>
            System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(nativeGame, "Lib", name == "nanosvg" ? "nanosvg.dll" : "libcairo-2.dll")));
        var diagnostics = new List<string>();
        var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (method, args) => {
            if (method.Name == "Debug" && args is [string format, object[] values])
                diagnostics.Add(string.Format(format, values));
            return null;
        });
        foreach (var locale in new[] { "en", "zh-cn" })
        {
            var translation = new TranslationService(locale, logger, null!, EnumLinebreakBehavior.AfterWord);
            translation.PreLoad(Path.Combine(nativeGame, "assets"));
            foreach (var domain in new[] { "vsslssmod", "game" })
            foreach (var pair in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText("assets/" + domain + "/lang/" + locale + ".json"))!)
                translation.GetAllEntries()[domain + ":" + pair.Key] = pair.Value;
            Lang.AvailableLanguages[locale] = translation;
        }
        Lang.ChangeLanguage("en");
        RuntimeEnv.GUIScale = 1;
        using var surface = new ImageSurface(Format.Argb32, 2, 2);
        using var pattern = new SurfacePattern(surface);
        var patterns = (IDictionary)typeof(GuiElement).GetField("cachedPatterns", All)!.GetValue(null)!;
        patterns[new AssetLocation("game:64@0.125-gui/backgrounds/soil.png")] = new KeyValuePair<SurfacePattern, ImageSurface>(pattern, surface);
        object? Default(MethodInfo m) => m.ReturnType == typeof(void) ? null : m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null;
        ICoreClientAPI api = null!;
        var width = 1280; var height = 720; var uploads = 0; var iconDraws = 0; var scissors = 0;
        var rendered = new List<(string Code, double X, double Y)>();
        bool failNextIcon = false;
        var mouseX = 0; var mouseY = 0;
        var inputApi = RoutingProxy.Make(typeof(IInputAPI), (m, _) => m.Name switch {
            "get_MouseX" => mouseX, "get_MouseY" => mouseY, _ => Default(m)
        });
        IconUtil icons = null!;
        var loaded = new List<GuiDialog>();
        var gui = RoutingProxy.Make(typeof(IGuiAPI), (m, a) => {
            switch (m.Name)
            {
                case "get_Text": return new TextDrawUtil();
                case "get_Icons": return icons;
                case "get_LoadedGuis": case "get_OpenedGuis": return loaded;
                case "CreateCompo":
                    var bounds = (ElementBounds)a![1]!;
                    bounds.WithParent(ElementBounds.Fixed(0, 0, width, height).WithEmptyParent());
                    bounds.ParentBounds.CalcWorldBounds();
                    return Activator.CreateInstance(typeof(GuiComposer), All, null, [api, bounds, a[0]!], null);
                case "LoadOrUpdateCairoTexture":
                    var image = (ImageSurface)a![0]!;
                    var texture = (LoadedTexture)a[2]!;
                    texture.TextureId = ++uploads; texture.Width = image.Width; texture.Height = image.Height;
                    return null;
                default: return Default(m);
            }
        });
        var render = RoutingProxy.Make(typeof(IRenderAPI), (m, a) => {
            if (m.Name == "get_FrameWidth") return width;
            if (m.Name == "get_FrameHeight") return height;
            if (m.Name == "PushScissor") scissors++;
            if (m.Name == "PopScissor") scissors--;
            if (m.Name == "RenderItemstackToGui")
            {
                Require(a![0] is ItemSlot { Inventory: not null }, "Food previews must provide an inventory to mod renderers.");
                Require(Math.Abs((double)a[3]! - 90) < .01, "Food previews must use the native creative grid depth.");
                rendered.Add((((ItemSlot)a[0]!).Itemstack!.Collectible.Code.Path, (double)a[1]!, (double)a[2]!));
                iconDraws++;
                if (failNextIcon) { failNextIcon = false; throw new InvalidOperationException("broken mod renderer fixture"); }
            }
            return Default(m);
        });
        var registry = RoutingProxy.Make(typeof(IClassRegistryAPI), (m, _) => Default(m));
        string? openedLink = null;
        var links = new Dictionary<string, Action<LinkTextComponent>> { ["handbook"] = link => openedLink = link.Href };
        var tasks = new Queue<Action>();
        var events = RoutingProxy.Make(typeof(IClientEventAPI), (m, a) => {
            if (m.Name == "EnqueueMainThreadTask") tasks.Enqueue((Action)a![0]!);
            return Default(m);
        });
        var dough = new Item { Code = new("game:dough-spelt"), ItemId = 1, CreativeInventoryTabs = ["food"],
            CollectibleBehaviors = [], Attributes = JsonObject.FromJson("""{"inPieProperties":{"partType":"Crust","texture":"game:test"}}""") };
        var onion = new Item { Code = new("game:vegetable-onion"), ItemId = 2, CreativeInventoryTabs = ["food"],
            NutritionProps = new() { FoodCategory = EnumFoodCategory.Vegetable, Satiety = 100 },
            CollectibleBehaviors = [], Attributes = JsonObject.FromJson("""{"inPieProperties":{"partType":"Filling","texture":"game:test"}}""") };
        var baked = new BlockPie { Code = new("game:pie-perfect"), BlockId = 1, Variant = new(new Dictionary<string, string> { ["state"] = "perfect" }),
            CollectibleBehaviors = [], Attributes = JsonObject.FromJson("""{"handbook":{"exclude":true}}""") };
        var playerEntity = new EntityPlayer();
        var player = FixtureClientPlayer.Make(playerEntity);
        var addonFilling = new AddonFilling { Code = new("addon:peppers"), ItemId = 3,
            NutritionProps = new() { FoodCategory = EnumFoodCategory.Vegetable, Satiety = 100 },
            CollectibleBehaviors = [], Attributes = onion.Attributes };
        var milk = new Item { Code = new("game:milkportion"), ItemId = 4, CollectibleBehaviors = [], Attributes = JsonObject.FromJson("""
            {"waterTightContainerProps":{"itemsPerLitre":100,"nutritionPropsPerLitre":{"satiety":150,"foodcategory":"Dairy"}}}
            """) };
        Item[] items = [dough, onion, addonFilling, milk];
        var world = RoutingProxy.Make(typeof(IClientWorldAccessor), (m, a) => m.Name switch {
            "get_Api" => api, "get_Items" => items, "get_Blocks" => new Block[] { baked }, "get_Player" => player,
            "GetItem" => items.FirstOrDefault(i => a![0] is int id ? i.ItemId == id : i.Code.Equals(a[0])),
            "GetBlock" => baked, _ => Default(m)
        });
        var recipes = new RecipeRegistrySystem();
        ModSystem? pinyin = null;
        var loader = RoutingProxy.Make(typeof(IModLoader), (m, args) => m.Name switch {
            "GetModSystem" when args is ["PinyinSearch.PinyinSearchModSystem"] => pinyin,
            "GetModSystem" when m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(RecipeRegistrySystem) => recipes,
            _ => Default(m)
        });
        api = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_ModLoader" => loader, "get_Gui" => gui, "get_Render" => render, "get_Logger" => logger, "get_Input" => inputApi,
            "get_ClassRegistry" => registry, "get_LinkProtocols" => links, "get_Event" => events, _ => Default(m)
        });
        foreach (var collectible in items.Cast<CollectibleObject>().Append(baked))
            typeof(CollectibleObject).GetField("api", All)!.SetValue(collectible, api);
        Require(!NutritionHandbookDialog.IsEdible(new ItemStack(dough), (IWorldAccessor)world, playerEntity),
            "Dough was marked directly edible from its nutrition profile.");
        var blocked = new InedibleItem { Code = new("addon:inedible"), NutritionProps = onion.NutritionProps };
        Require(!NutritionHandbookDialog.IsEdible(new ItemStack(blocked), (IWorldAccessor)world, playerEntity),
            "An addon's nutrition properties override was ignored.");
        Require(NutritionHandbookDialog.IsEdible(new ItemStack(milk), (IWorldAccessor)world, playerEntity),
            "Drinkable liquid portions were hidden.");
        var ingredient = new Item { Code = new("addon:ingredient"), Attributes = JsonObject.FromJson("""
            {"waterTightContainerProps":{"itemsPerLitre":100,"nutritionPropsPerLitreWhenInMeal":{"satiety":150,"foodcategory":"Grain"}}}
            """) };
        Require(!NutritionHandbookDialog.IsEdible(new ItemStack(ingredient), (IWorldAccessor)world, playerEntity),
            "A meal-only liquid ingredient was marked drinkable.");
        var vessel = new DrinkingVessel { Code = new("addon:cup"), BlockId = 2, CollectibleBehaviors = [],
            Attributes = JsonObject.FromJson("""{"canDrinkFrom":true}""") };
        typeof(CollectibleObject).GetField("api", All)!.SetValue(vessel, api);
        var cup = new ItemStack(vessel);
        Require(!NutritionHandbookDialog.IsEdible(cup, (IWorldAccessor)world, playerEntity),
            "An empty drinking vessel was marked edible.");
        vessel.SetContent(cup, new ItemStack(milk, 100));
        Require(NutritionHandbookDialog.IsEdible(cup, (IWorldAccessor)world, playerEntity),
            "A filled drinking vessel was hidden.");
        vessel.Attributes = JsonObject.FromJson("""{"canDrinkFrom":false}""");
        Require(!NutritionHandbookDialog.IsEdible(cup, (IWorldAccessor)world, playerEntity),
            "A storage-only liquid container was marked drinkable.");
        icons = new IconUtil(api);
        var bridge = (SeraphClientBridge)RuntimeHelpers.GetUninitializedObject(typeof(SeraphClientBridge));
        var type = typeof(SeraphClientBridge).Assembly.GetType("Seraph.Client.NutritionHandbookDialog", true)!;
        GuiDialog dialog = null!;
        IList entries = null!;
        var obsolete = new Item { Code = new("primitivesurvival:fishfillet-raw"), CreativeInventoryTabs = [] };
        Require(!NutritionHandbookDialog.PreviewStacks(obsolete, api).Any(), "Hidden foods must stay excluded.");
        var loading = type.GetField("loading", All)!;
        var catalog = System.Text.Json.JsonSerializer.Deserialize<FoodCatalog>(
            File.ReadAllText("assets/vsslssmod/config/foods.json"))!;
        typeof(SeraphClientBridge).GetProperty("Foods", All)!.SetValue(bridge, catalog);
        using (var cancelled = new NutritionHandbookDialog(api, bridge))
        {
            cancelled.TryOpen();
            cancelled.TryClose();
            Require(loading.GetValue(cancelled) == null && cancelled.SingleComposer is null,
                "Closing during loading retained a registry iterator or GUI textures.");
        }
        foreach (var locale in new[] { "en", "zh-cn" })
        {
            Lang.ChangeLanguage(locale);
            dialog?.TryClose();
            dialog?.Dispose();
            if (locale == "zh-cn" && pinyinArchive is not null) pinyin = LoadPinyin(pinyinArchive, api);
            dialog = new NutritionHandbookDialog(api, bridge);
            Require(dialog.DrawOrder < 0.2, "The native handbook must render above the nutrition handbook.");
            dialog.TryOpen();
            entries = (IList)type.GetField("entries", All)!.GetValue(dialog)!;
            Require(entries.Count == 0 && loading.GetValue(dialog) != null, "Opening the dialog enumerated the registry synchronously.");
            dialog.SingleComposer.GetTextInput("nutrition-search").SetValue(pinyin is null ? "game:dough-spelt" : "yangcong");
            for (var frame = 0; frame < 100 && loading.GetValue(dialog) != null; frame++) Call("ContinueLoading");
            Require(loading.GetValue(dialog) == null && Count() == (pinyin is null ? 0 : 3), "Search entered while loading was lost.");
            dialog.SingleComposer.GetTextInput("nutrition-search").SetValue("");
            Require(entries.Count == 10, "Expected four ingredient samples and six baked pies. " + string.Join(" ", diagnostics));
            Call("Filter");
            Require(Count() == 9 && dialog.SingleComposer.GetToggleButton("nutrition-edible").On,
                "The edible filter must start pressed and hide dough.");
            var input = dialog.SingleComposer.GetTextInput("nutrition-search");
            if (locale == "zh-cn")
            {
                input.SetValue("洋葱");
                var expected = Grid().Entries;
                Require(expected.Length == 3, "Expected an onion and two onion pies.");
                foreach (var query in new[] { "yangcong", "yc", "YC", "yang葱", "yancong", "yangchong" })
                {
                    input.SetValue(query);
                    Require(pinyin is null ? Count() == 0 : Grid().Entries.SequenceEqual(expected),
                        $"Unexpected match order for {query}: {string.Join(", ", Grid().Entries.Select(e => e.Name))}");
                }
                input.SetValue(new string('a', 64));
                Require(Count() == 0, "Overlong pinyin input matched an unrelated food.");
                if (pinyin is not null)
                {
                    input.SetValue("yangcongxianbing");
                    Require(Count() == 2 && Grid().Entries.All(e => e.Stack.Block is BlockPie), "Missing pie variants after long input.");
                    ClickButton("nutrition-sort-content");
                    Require(Grid().Entries[0].Dose.EnergyKJ > Grid().Entries[1].Dose.EnergyKJ, "Pinyin overrode content sorting.");
                    ClickButton("nutrition-sort-name");
                    input.SetValue("miantuan");
                    Require(Grid().Entries.All(e => e.Stack.Item != dough), "Pinyin bypassed the edible filter.");
                    ClickButton("nutrition-edible");
                    Require(Grid().Entries.Any(e => e.Stack.Item == dough), "Pinyin missed a hidden ingredient.");
                    ClickButton("nutrition-edible");
                    Console.WriteLine("PASS installed Pinyin Search in the nutrition grid: full spelling, initials, mixed input, fuzzy matching, filters and ordering");
                }
            }
            input.SetValue("game:dough-spelt");
            Require(Count() == 0, "Searching bypassed the edible filter.");
            ClickButton("nutrition-edible");
            Require(Count() == 1 && !dialog.SingleComposer.GetToggleButton("nutrition-edible").On,
                "Disabling the filter must reveal the matching ingredient.");
            Call("Compose");
            Require(!dialog.SingleComposer.GetToggleButton("nutrition-edible").On && Count() == 1,
                "Recomposing reset the user's edible filter.");
            ClickButton("nutrition-edible");
            input = dialog.SingleComposer.GetTextInput("nutrition-search");
            input.SetValue(locale == "en" ? "Onion pie" : "洋葱派");
            Require(Count() == 2, "Search missed native onion pie variants in " + locale);
            var energies = new List<double>();
            foreach (var entry in Grid().Entries)
            {
                var contents = baked.GetNonEmptyContents((IWorldAccessor)world, entry.Stack);
                var wholeStack = entry.Stack.Clone();
                wholeStack.Attributes.SetInt("pieSize", 4);
                Require(!NutritionHandbookDialog.IsEdible(wholeStack, (IWorldAccessor)world, playerEntity),
                    "A whole pie that needs cutting was marked directly edible.");
                var raw = new BlockPie { Code = new("game:pie-raw"), BlockId = 3,
                    Variant = new(new Dictionary<string, string> { ["state"] = "raw" }), CollectibleBehaviors = [] };
                var rawSlice = new ItemStack(raw);
                raw.SetContents(rawSlice, contents);
                rawSlice.Attributes.SetInt("pieSize", 1);
                Require(!NutritionHandbookDialog.IsEdible(rawSlice, (IWorldAccessor)world, playerEntity),
                    "A raw pie slice was marked edible.");
                Require(contents.All(i => i.StackSize == 2) && contents.Length is 5 or 6, "Wrong native ingredient quantities.");
                var energy = entry.Dose.EnergyKJ;
                var whole = catalog.MealComposition((IWorldAccessor)world, entry.Stack, contents, true);
                Require(NutritionItemGrid.SelectionText(entry, "all").Contains(Lang.Get("vsslssmod:nutrition-per-pie-slice")),
                    "The nutrition tooltip lost the pie slice basis.");
                Require(energy > 0 && Math.Abs(energy - whole.EnergyKJ / 4) < 1e-6, "Wrong pie slice nutrition.");
                energies.Add(energy);
                type.GetMethod("OpenRecipe", All)!.Invoke(dialog, [entry.Stack]);
                tasks.Dequeue()();
                Require(openedLink == "handbook://handbook-mealrecipe-mixed-vegetable-pie", "Wrong native pie recipe page.");
            }
            Require(energies.Distinct().Count() == 2, "Top crust did not change slice nutrition.");
            entries.Clear();
            input.SetValue("");
        }
        for (var i = 0; i < 200; i++)
        {
            var dose = new FoodDose { WaterL = i / 1000d + .01, EnergyKJ = i };
            dose.Nutrients[0] = i % 2 == 0 ? i + 1 : 0;
            dose.Known[0] = true;
            var stack = new ItemStack(new Item { Code = new("test:food-" + i), ItemId = i + 1 });
            entries.Add(new NutritionHandbookDialog.Entry(stack, "Food " + i, "nutrition-per-portion", dose, true));
        }
        void Call(string method) => type.GetMethod(method, All)!.Invoke(dialog, null);
        void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
        NutritionItemGrid Grid() => (NutritionItemGrid)dialog.SingleComposer.GetSlotGrid("nutrition-grid");
        int Count() => Grid().Entries.Length;
        string FirstFood() => Grid().renderedSlots[0].Itemstack!.Collectible.Code.Path;
        void ClickButton(string key)
        {
            var button = dialog.SingleComposer.GetToggleButton(key);
            var click = new MouseEvent((int)(button.Bounds.renderX + 4), (int)(button.Bounds.renderY + 4), EnumMouseButton.Left, 0);
            dialog.OnMouseDown(click); dialog.OnMouseUp(click);
        }
        foreach (var locale in new[] { "en", "zh-cn" })
        foreach (var scale in new[] { 1d, 1.25, 1.5 })
        foreach (var size in new[] { (1280, 720), (800, 480), (540, 400) })
        {
            Lang.ChangeLanguage(locale); RuntimeEnv.GUIScale = (float)scale;
            (width, height) = ((int)(size.Item1 * scale), (int)(size.Item2 * scale));
            dialog.ClearComposers(); Call("Compose");
            Require(Count() == 200, "Catalogue lost entries.");
            Require(new ItemStack(new Item { Code = new("game:jamhoneyportion") }).GetName() == (locale == "zh-cn" ? "蜂蜜" : "Honey"),
                "Honey ingredient must have a translated item name in both the catalogue and native tooltip.");
            var composer = dialog.SingleComposer;
            var contentSort = composer.GetToggleButton("nutrition-sort-content");
            var nameSort = composer.GetToggleButton("nutrition-sort-name");
            var edible = composer.GetToggleButton("nutrition-edible");
            Require(contentSort.Bounds.fixedX + contentSort.Bounds.fixedWidth < nameSort.Bounds.fixedX
                && nameSort.Bounds.fixedX + nameSort.Bounds.fixedWidth < edible.Bounds.fixedX
                && contentSort.Bounds.fixedX >= 16
                && edible.Bounds.fixedX + edible.Bounds.fixedWidth <= composer.Bounds.fixedWidth - 16
                && edible.Bounds.fixedY == 4 && nameSort.Bounds.fixedY == 4 && contentSort.Bounds.fixedY == 4
                && edible.Bounds.fixedX + edible.Bounds.fixedWidth <= composer.Bounds.fixedWidth - 82
                && edible.Bounds.fixedY + edible.Bounds.fixedHeight < composer.GetTextInput("nutrition-search").Bounds.fixedY,
                "Handbook buttons overlap the title controls, search input or each other.");
            Require(FirstFood() == "food-0", "Default order must be by name.");
            Require(composer.GetToggleButton("nutrition-sort-name").On && !composer.GetToggleButton("nutrition-sort-content").On,
                "Only the default name sort must appear pressed.");
            Require(edible.On, "Edible filter lost its pressed state after resizing.");
            ClickButton("nutrition-edible");
            Require(!edible.On && Count() == 200 && nameSort.On, "Edible filter changed the sort state.");
            ClickButton("nutrition-sort-content");
            ClickButton("nutrition-sort-content");
            Require(composer.GetToggleButton("nutrition-sort-content").On && !composer.GetToggleButton("nutrition-sort-name").On,
                "Repeated clicks must keep the selected sort pressed and the other released.");
            Require(FirstFood() == "food-199", "All-food content order must use energy descending.");
            type.GetField("category", All)!.SetValue(dialog, "carbohydrate"); Call("Filter");
            Require(FirstFood() == "food-198", "Selected nutrient must control content order.");
            var emphasized = NutritionItemGrid.SelectionText(Grid().Entries[0], "carbohydrate");
            Require(emphasized.Contains("<strong><font color=\"#ff4040\">" + Lang.Get("vsslssmod:nutrition-category-carbohydrate") + " 199 g</font></strong>"),
                "The hover tooltip must emphasize the nutrient used for sorting.");
            ClickButton("nutrition-sort-name");
            Require(!edible.On, "Sorting reset the edible filter.");
            ClickButton("nutrition-edible");
            Require(composer.GetToggleButton("nutrition-sort-name").On && !composer.GetToggleButton("nutrition-sort-content").On,
                "Switching sort must transfer the pressed state.");
            Require(FirstFood() == "food-0", "Name button must restore alphabetical order.");
            type.GetField("category", All)!.SetValue(dialog, "all"); Call("Filter");
            Require(!NutritionItemGrid.SelectionText(Grid().Entries[0], "all").Contains("<strong>"),
                "Returning to all foods must clear the previous nutrient highlight.");
            var grid = Grid();
            var clip = grid.InsideClipBounds;
            var labels = new[] { "all", "water", "carbohydrate", "protein", "fat", "fiber", "electrolytes", "calcium", "iron", "zinc", "a", "c", "bcomplex" };
            var categoryTabs = composer.GetVerticalTab("nutrition-categories");
            var tabBounds = categoryTabs.Bounds;
            var nativeTabs = (GuiTab[])typeof(GuiElementVerticalTabs).GetField("tabs", All)!.GetValue(categoryTabs)!;
            Require(nativeTabs.Length == labels.Length, "Inactive vitamin categories remain visible.");
            var nativeWidths = (int[])typeof(GuiElementVerticalTabs).GetField("tabWidths", All)!.GetValue(categoryTabs)!;
            var tabHeight = (double)typeof(GuiElementVerticalTabs).GetField("tabHeight", All)!.GetValue(categoryTabs)!;
            Require(tabBounds.fixedX < 0 && tabBounds.fixedX + tabBounds.fixedWidth == 0 && clip.fixedX == GuiStyle.ElementToDialogPadding + 6,
                "Categories are embedded in the content instead of attached to the left window edge.");
            Require(tabBounds.absX >= 0 && tabBounds.absX + tabBounds.OuterWidth <= width,
                "External category tabs leave the screen.");
            for (var i = 0; i < labels.Length; i++)
            {
                Require(nativeWidths[i] <= tabBounds.InnerWidth && (i + 1) * tabHeight + i * 2 * scale <= tabBounds.InnerHeight + .01,
                    "Native category labels exceed their width or height.");
                mouseX = (int)(tabBounds.absX + tabBounds.InnerWidth - nativeWidths[i] / 2);
                mouseY = (int)(tabBounds.absY + i * (tabHeight + 2 * scale) + tabHeight / 2);
                var click = new MouseEvent(mouseX, mouseY, EnumMouseButton.Left, 0);
                categoryTabs.OnMouseDownOnElement(api, click);
                Require(click.Handled && categoryTabs.ActiveElement == i && nativeTabs[i].Active
                    && nativeTabs.Count(tab => tab.Active) == 1,
                    "Native category click failed to select exactly one tab.");
                Require((string)type.GetField("category", All)!.GetValue(dialog)! == labels[i],
                    "Category click did not update the nutrient filter.");
            }
            categoryTabs.SetValue(0);
            var input = composer.GetTextInput("nutrition-search");
            input.SetValue("food-199");
            Require(Count() == 1 && ReferenceEquals(input, dialog.SingleComposer.GetTextInput("nutrition-search")), "Search loses focus or cannot match codes.");
            input.SetValue("no matches"); Require(Count() == 0, "Empty search result retained rows.");
            input.SetValue("");
            type.GetField("category", All)!.SetValue(dialog, "carbohydrate"); Call("Filter"); Require(Count() == 100, "Nutrient filter includes absent nutrients.");
            type.GetField("category", All)!.SetValue(dialog, "all"); Call("Filter");
            var scrollbar = composer.GetScrollbar("nutrition-scroll");
            Require(scrollbar.Bounds.absX > clip.absX + clip.OuterWidth
                && scrollbar.Bounds.absX + scrollbar.Bounds.OuterWidth < composer.Bounds.absX + composer.Bounds.OuterWidth,
                $"Scrollbar at {scrollbar.Bounds.absX} must clear the grid ending at {clip.absX + clip.OuterWidth} and stay inside the dialog ending at {composer.Bounds.absX + composer.Bounds.OuterWidth}.");
            var pitch = GuiElementPassiveItemSlot.unscaledSlotSize + GuiElementItemSlotGridBase.unscaledSlotPadding;
            var columns = grid.SlotBounds.Count(b => b.fixedY == 0);
            var rows = grid.SlotBounds.Length / columns - 1;
            Require(columns is >= 6 and <= 15 && rows is >= 4 and <= 9 && (size.Item1 < 1280 || columns == 15 && rows == 9),
                "The responsive viewport must fit the native creative grid.");
            Require(grid.SlotBounds[columns - 1].absX + grid.SlotBounds[columns - 1].OuterWidth <= clip.absX + clip.OuterWidth,
                "Last column clipped.");
            var elements = (IDictionary)typeof(GuiComposer).GetField("interactiveElements", All)!.GetValue(composer)!;
            Require(!elements.Keys.Cast<string>().Any(k => k.StartsWith("food-name-") || k.StartsWith("food-nutrients-")),
                "Scrolled item grid still contains food label elements.");
            var before = uploads;
            var maxRows = (Count() + columns - 1) / columns - rows;
            foreach (var offset in new[] { 0d, 25, pitch - .25, pitch, 2 * pitch + 20, maxRows * pitch, 0, pitch + 20 })
            {
                scrollbar.CurrentYPosition = (float)(offset * scale);
                scrollbar.TriggerChanged();
                rendered.Clear();
                grid.RenderInteractiveElements(.016f);
                var first = (int)(offset / pitch) * columns;
                Require(rendered.Count > 0 && rendered.Count <= (rows + 1) * columns, "Grid drew outside its viewport.");
                for (var i = 0; i < rendered.Count; i++)
                {
                    var (code, x, y) = rendered[i];
                    var idx = first + i;
                    var center = GuiElementItemSlotGridBase.unscaledSlotPadding + GuiElementPassiveItemSlot.unscaledSlotSize / 2;
                    Require(code == "food-" + idx && Math.Abs(x - clip.renderX - (center + idx % columns * pitch) * scale) < .1
                        && Math.Abs(y - clip.renderY - (center + idx / columns * pitch - offset) * scale) < .1,
                        $"Wrong slot after scrolling {offset} at {scale}x. Expected {idx}, got {code} at {x},{y}.");
                }
                if (offset == maxRows * pitch) Require(rendered[^1].Code == "food-199", "Last food is unreachable.");
            }
            Require(uploads == before, "Scrolling rebuilt GUI textures.");
            var visible = grid.SlotBounds[columns + 2];
            var clickX = (int)(visible.absX + 20); var clickY = (int)(visible.absY + 20);
            mouseX = clickX;
            mouseY = clickY;
            openedLink = null;
            dialog.OnMouseDown(new MouseEvent(clickX, clickY, EnumMouseButton.Right, 0));
            dialog.OnMouseUp(new MouseEvent(clickX, clickY, EnumMouseButton.Right, 0));
            Require(tasks.Count == 0, "Right clicks must not open recipes or move inventory items.");
            dialog.OnMouseDown(new MouseEvent(clickX, clickY, EnumMouseButton.Left, 0));
            dialog.OnMouseUp(new MouseEvent(clickX, clickY, EnumMouseButton.Left, 0));
            Require(tasks.Count == 1 && openedLink is null, "Recipe navigation must be deferred until mouse dispatch finishes.");
            tasks.Dequeue()();
            Require(openedLink == "handbook://item-test:food-" + (2 * columns + 2),
                "A scrolled food slot must open its own native recipe page.");
            Require(dialog.IsOpened(), "Opening a handbook recipe must leave the nutrition handbook open.");
            grid.OnMouseDownOnElement(api, new MouseEvent(clickX, (int)clip.absY - 2, EnumMouseButton.Left, 0));
            grid.OnMouseDownOnElement(api, new MouseEvent((int)(visible.absX + visible.OuterWidth + 1), clickY, EnumMouseButton.Left, 0));
            Require(tasks.Count == 0, "Clipped slots and gaps must ignore clicks.");
            var beforeFailure = iconDraws;
            failNextIcon = true;
            grid.RenderInteractiveElements(.016f);
            Require(scissors == 0 && iconDraws > beforeFailure + 1,
                "One broken food renderer must release clipping and allow the next food icon to render.");
            input.SetValue("food-199");
            Require(grid.FirstIndex == 0 && FirstFood() == "food-199", "Search failed to rebind the first slot.");
            grid.OnMouseDownOnElement(api, new MouseEvent(clickX, clickY, EnumMouseButton.Left, 0));
            Require(tasks.Count == 0, "Empty grid cells opened a stale recipe.");
            input.SetValue("food-");
            var wheel = new MouseWheelEventArgs { delta = -1, deltaPrecise = -1 };
            dialog.OnMouseWheel(wheel);
            Require(wheel.IsHandled && grid.FirstIndex == 2 * columns, "A wheel notch must advance two native rows.");
            var anchor = grid.Entries[grid.FirstIndex];
            composer.ReCompose();
            Require(Count() == 200 && grid.Entries[grid.FirstIndex] == anchor && FirstFood() == anchor.Stack.Collectible.Code.Path,
                "Native texture recomposition invalidated the visible grid.");
            width += (int)(2 * pitch * scale);
            rendered.Clear();
            dialog.OnRenderGUI(.016f);
            dialog.OnFinalizeFrame(.016f);
            Require(Grid() != grid && scissors == 0 && rendered.Any(item => item.Code == anchor.Stack.Collectible.Code.Path)
                && dialog.SingleComposer.GetTextInput("nutrition-search").GetText() == "food-",
                "A live resize lost the current food, search or clipping state.");
            dialog.SingleComposer.GetTextInput("nutrition-search").SetValue("");
        }
        dialog.OnGuiClosed();
        Require(dialog.SingleComposer is null, "Closing the handbook retains GUI textures.");
        dialog.Dispose();
        Console.WriteLine("PASS native Cairo nutrition window in 2 languages x 3 scales x 3 viewport sizes: edible toggle, ingredient/meal/drink classification, title-bar buttons, tabs, search, filters, creative grid geometry, click alignment, scrolling and disposal (mock GPU)");
    }
}
