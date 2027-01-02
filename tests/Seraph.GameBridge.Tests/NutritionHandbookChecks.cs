using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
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
    internal static void Run(string nativeGame)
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
                Require(Math.Abs((double)a[3]! - 100) < .01, "Food preview depth must stay within the GUI clipping range.");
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
        var loader = RoutingProxy.Make(typeof(IModLoader), (m, _) => m.Name == "GetModSystem"
            && m.GetGenericArguments()[0] == typeof(RecipeRegistrySystem) ? recipes : Default(m));
        api = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_ModLoader" => loader, "get_Gui" => gui, "get_Render" => render, "get_Logger" => logger, "get_Input" => inputApi,
            "get_ClassRegistry" => registry, "get_LinkProtocols" => links, "get_Event" => events, _ => Default(m)
        });
        foreach (var collectible in items.Cast<CollectibleObject>().Append(baked))
            typeof(CollectibleObject).GetField("api", All)!.SetValue(collectible, api);
        Require(!NutritionHandbookDialog.IsEdible(new DummySlot(new ItemStack(dough)), (IWorldAccessor)world, playerEntity),
            "Dough was marked directly edible from its nutrition profile.");
        var blocked = new InedibleItem { Code = new("addon:inedible"), NutritionProps = onion.NutritionProps };
        Require(!NutritionHandbookDialog.IsEdible(new DummySlot(new ItemStack(blocked)), (IWorldAccessor)world, playerEntity),
            "An addon's nutrition properties override was ignored.");
        Require(NutritionHandbookDialog.IsEdible(new DummySlot(new ItemStack(milk)), (IWorldAccessor)world, playerEntity),
            "Drinkable liquid portions were hidden.");
        var ingredient = new Item { Code = new("addon:ingredient"), Attributes = JsonObject.FromJson("""
            {"waterTightContainerProps":{"itemsPerLitre":100,"nutritionPropsPerLitreWhenInMeal":{"satiety":150,"foodcategory":"Grain"}}}
            """) };
        Require(!NutritionHandbookDialog.IsEdible(new DummySlot(new ItemStack(ingredient)), (IWorldAccessor)world, playerEntity),
            "A meal-only liquid ingredient was marked drinkable.");
        var vessel = new DrinkingVessel { Code = new("addon:cup"), BlockId = 2, CollectibleBehaviors = [],
            Attributes = JsonObject.FromJson("""{"canDrinkFrom":true}""") };
        typeof(CollectibleObject).GetField("api", All)!.SetValue(vessel, api);
        var cup = new ItemStack(vessel);
        Require(!NutritionHandbookDialog.IsEdible(new DummySlot(cup), (IWorldAccessor)world, playerEntity),
            "An empty drinking vessel was marked edible.");
        vessel.SetContent(cup, new ItemStack(milk, 100));
        Require(NutritionHandbookDialog.IsEdible(new DummySlot(cup), (IWorldAccessor)world, playerEntity),
            "A filled drinking vessel was hidden.");
        vessel.Attributes = JsonObject.FromJson("""{"canDrinkFrom":false}""");
        Require(!NutritionHandbookDialog.IsEdible(new DummySlot(cup), (IWorldAccessor)world, playerEntity),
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
            dialog = new NutritionHandbookDialog(api, bridge);
            Require(dialog.DrawOrder < 0.2, "The native handbook must render above the nutrition handbook.");
            dialog.TryOpen();
            entries = (IList)type.GetField("entries", All)!.GetValue(dialog)!;
            Require(entries.Count == 0 && loading.GetValue(dialog) != null, "Opening the dialog enumerated the registry synchronously.");
            dialog.SingleComposer.GetTextInput("nutrition-search").SetValue("game:dough-spelt");
            for (var frame = 0; frame < 100 && loading.GetValue(dialog) != null; frame++) Call("ContinueLoading");
            Require(loading.GetValue(dialog) == null && Count() == 0, "Search entered while loading was lost.");
            dialog.SingleComposer.GetTextInput("nutrition-search").SetValue("");
            Require(entries.Count == 10, "Expected four ingredient samples and six baked pies. " + string.Join(" ", diagnostics));
            Call("Filter");
            Require(Count() == 9 && dialog.SingleComposer.GetToggleButton("nutrition-edible").On,
                "The edible filter must start pressed and hide dough.");
            var input = dialog.SingleComposer.GetTextInput("nutrition-search");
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
            foreach (var row in (Array)type.GetField("displayed", All)!.GetValue(dialog)!)
            {
                var slot = (DummySlot)row.GetType().GetProperty("Slot")!.GetValue(row)!;
                var contents = baked.GetNonEmptyContents((IWorldAccessor)world, slot.Itemstack);
                var wholeStack = slot.Itemstack!.Clone();
                wholeStack.Attributes.SetInt("pieSize", 4);
                Require(!NutritionHandbookDialog.IsEdible(new DummySlot(wholeStack), (IWorldAccessor)world, playerEntity),
                    "A whole pie that needs cutting was marked directly edible.");
                var raw = new BlockPie { Code = new("game:pie-raw"), BlockId = 3,
                    Variant = new(new Dictionary<string, string> { ["state"] = "raw" }), CollectibleBehaviors = [] };
                var rawSlice = new ItemStack(raw);
                raw.SetContents(rawSlice, contents);
                rawSlice.Attributes.SetInt("pieSize", 1);
                Require(!NutritionHandbookDialog.IsEdible(new DummySlot(rawSlice), (IWorldAccessor)world, playerEntity),
                    "A raw pie slice was marked edible.");
                Require(contents.All(i => i.StackSize == 2) && contents.Length is 5 or 6, "Wrong native ingredient quantities.");
                var energy = (double)row.GetType().GetProperty("Energy")!.GetValue(row)!;
                var whole = catalog.MealComposition((IWorldAccessor)world, slot.Itemstack!, contents, true);
                Require(energy > 0 && Math.Abs(energy - whole.EnergyKJ / 4) < 1e-6, "Wrong pie slice nutrition.");
                energies.Add(energy);
                type.GetMethod("OpenRecipe", All)!.Invoke(dialog, [slot.Itemstack]);
                tasks.Dequeue()();
                Require(openedLink == "handbook://handbook-mealrecipe-mixed-vegetable-pie", "Wrong native pie recipe page.");
            }
            Require(energies.Distinct().Count() == 2, "Top crust did not change slice nutrition.");
            entries.Clear();
            input.SetValue("");
        }
        var entryType = type.GetNestedType("Entry", All)!;
        for (var i = 0; i < 200; i++)
        {
            var nutrients = new double[13]; var known = new bool[13];
            nutrients[0] = i % 2 == 0 ? i + 1 : 0; known[0] = true;
            var inventory = new DummyInventory(api);
            var preview = new DummySlot(new ItemStack(new Item { Code = new("test:food-" + i), ItemId = i + 1 }), inventory);
            inventory[0] = preview;
            entries.Add(Activator.CreateInstance(entryType, All, null,
                [preview, "Food " + i, new KeyValuePair<string, string>[] {
                    new("", "Per portion"), new("water", "Water 50 mL"), new("carbohydrate", "Carbohydrate 10 g"),
                    new("protein", "Protein 5 g"), new("calcium", "Calcium 1 %")
                 }, i / 1000d + .01, (double)i, nutrients, known, true], null));
        }
        void Call(string method) => type.GetMethod(method, All)!.Invoke(dialog, null);
        void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
        int Count() => ((Array)type.GetField("displayed", All)!.GetValue(dialog)!).Length;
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
            Require(composer.GetDynamicText("food-name-0").GetText() == "Food 0", "Default order must be by name.");
            Require(composer.GetToggleButton("nutrition-sort-name").On && !composer.GetToggleButton("nutrition-sort-content").On,
                "Only the default name sort must appear pressed.");
            Require(edible.On, "Edible filter lost its pressed state after resizing.");
            ClickButton("nutrition-edible");
            Require(!edible.On && Count() == 200 && nameSort.On, "Edible filter changed the sort state.");
            ClickButton("nutrition-sort-content");
            ClickButton("nutrition-sort-content");
            Require(composer.GetToggleButton("nutrition-sort-content").On && !composer.GetToggleButton("nutrition-sort-name").On,
                "Repeated clicks must keep the selected sort pressed and the other released.");
            Require(composer.GetDynamicText("food-name-0").GetText() == "Food 199", "All-food content order must use energy descending.");
            type.GetField("category", All)!.SetValue(dialog, "carbohydrate"); Call("Filter");
            Require(composer.GetDynamicText("food-name-0").GetText() == "Food 198", "Selected nutrient must control content order.");
            var emphasized = composer.GetRichtext("food-nutrients-0").Components.OfType<RichTextComponent>()
                .Where(c => c.Font.FontWeight == FontWeight.Bold).ToArray();
            Require(emphasized.Length == 1 && emphasized[0].DisplayText == "Carbohydrate 10 g"
                && emphasized[0].Font.Color[0] == 1 && emphasized[0].Font.Color[1] < .5,
                "Only the selected nutrient text and amount must be bold red.");
            ClickButton("nutrition-sort-name");
            Require(!edible.On, "Sorting reset the edible filter.");
            ClickButton("nutrition-edible");
            Require(composer.GetToggleButton("nutrition-sort-name").On && !composer.GetToggleButton("nutrition-sort-content").On,
                "Switching sort must transfer the pressed state.");
            Require(composer.GetDynamicText("food-name-0").GetText() == "Food 0", "Name button must restore alphabetical order.");
            type.GetField("category", All)!.SetValue(dialog, "all"); Call("Filter");
            Require(composer.GetRichtext("food-nutrients-0").Components.OfType<RichTextComponent>().All(c => c.Font.FontWeight != FontWeight.Bold),
                "Returning to all foods must clear the previous nutrient highlight.");
            var clip = (ElementBounds)type.GetField("clip", All)!.GetValue(dialog)!;
            var labels = new[] { "all", "water", "carbohydrate", "protein", "fat", "fiber", "electrolytes", "calcium", "iron", "zinc", "a", "c", "bcomplex" };
            var categoryTabs = composer.GetVerticalTab("nutrition-categories");
            var tabBounds = categoryTabs.Bounds;
            var nativeTabs = (GuiTab[])typeof(GuiElementVerticalTabs).GetField("tabs", All)!.GetValue(categoryTabs)!;
            Require(nativeTabs.Length == labels.Length, "Inactive vitamin categories remain visible.");
            var nativeWidths = (int[])typeof(GuiElementVerticalTabs).GetField("tabWidths", All)!.GetValue(categoryTabs)!;
            var tabHeight = (double)typeof(GuiElementVerticalTabs).GetField("tabHeight", All)!.GetValue(categoryTabs)!;
            Require(tabBounds.fixedX < 0 && tabBounds.fixedX + tabBounds.fixedWidth == 0 && clip.fixedX == 16,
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
            Require(scrollbar.Bounds.fixedX >= clip.fixedX + clip.fixedWidth + 4
                && scrollbar.Bounds.fixedX + scrollbar.Bounds.fixedWidth <= composer.Bounds.fixedWidth - 24,
                "Scrollbar must have a gap from content and an inner margin from the window border.");
            scrollbar.CurrentYPosition = 25; scrollbar.TriggerChanged();
            var before = uploads;
            scrollbar.CurrentYPosition = 26; scrollbar.TriggerChanged();
            Require(uploads == before, "Sub-row scrolling recreated text textures.");
            var rowHeight = (double)type.GetField("rowHeight", All)!.GetValue(dialog)!;
            scrollbar.CurrentYPosition = (float)(rowHeight * scale + 1); scrollbar.TriggerChanged();
            Require(uploads > before && uploads - before <= 2, "Scrolling one row rebuilt text for overlapping foods.");
            scrollbar.CurrentYPosition = (float)((30 * rowHeight + 20) * scale); scrollbar.TriggerChanged();
            Require(composer.GetDynamicText("food-name-0").GetText() != "Food 0", "Scrolling does not update rows.");
            var elements = (IDictionary)typeof(GuiComposer).GetField("interactiveElements", All)!.GetValue(composer)!;
            var previews = elements.Values.OfType<GuiElement>().Where(e => e.GetType().Name == "NutritionItemSlot").ToArray();
            var visible = previews.First(e => e.Bounds.renderY > clip.renderY && e.Bounds.renderY + e.Bounds.OuterHeight < clip.renderY + clip.OuterHeight);
            var clickX = (int)(visible.Bounds.renderX + 20); var clickY = (int)(visible.Bounds.renderY + 20);
            openedLink = null;
            visible.OnMouseDownOnElement(api, new MouseEvent(clickX, clickY, EnumMouseButton.Right, 0));
            Require(tasks.Count == 0, "Right clicks must not open recipes or move inventory items.");
            visible.OnMouseDownOnElement(api, new MouseEvent(clickX, clickY, EnumMouseButton.Left, 0));
            Require(tasks.Count == 1 && openedLink is null, "Recipe navigation must be deferred until mouse dispatch finishes.");
            var slotIndex = Array.IndexOf(previews, visible);
            var foodName = composer.GetDynamicText("food-name-" + slotIndex).GetText();
            tasks.Dequeue()();
            Require(openedLink == "handbook://item-test:food-" + foodName.Substring("Food ".Length),
                "A scrolled food slot must open its own native recipe page.");
            Require(dialog.IsOpened(), "Opening a handbook recipe must leave the nutrition handbook open.");
            var clipped = previews.First(e => e.Bounds.renderY < clip.renderY);
            clipped.OnMouseDownOnElement(api, new MouseEvent((int)clipped.Bounds.renderX + 10, (int)clip.renderY - 2, EnumMouseButton.Left, 0));
            Require(tasks.Count == 0, "Clipped rows must not receive clicks outside the food list.");
            foreach (var element in previews) element.RenderInteractiveElements(.016f);
            Require(iconDraws > 0, "List icons never render.");
            var beforeFailure = iconDraws;
            failNextIcon = true;
            foreach (var element in previews) element.RenderInteractiveElements(.016f);
            Require(scissors == 0 && iconDraws > beforeFailure + 1,
                "One broken food renderer must release clipping and allow the next food icon to render.");
        }
        dialog.OnGuiClosed();
        Require(dialog.SingleComposer is null, "Closing the handbook retains GUI textures.");
        dialog.Dispose();
        VerifyCatalogIndexAndCache(api, world, catalog, baked, items, type, All, Require);
        Console.WriteLine("PASS native Cairo nutrition window in 2 languages x 3 scales x 3 viewport sizes: edible toggle, ingredient/meal/drink classification, title-bar buttons, tabs, search, filters, scrolling and disposal (mock GPU)");
    }

    private static void VerifyCatalogIndexAndCache(
        ICoreClientAPI api,
        object world,
        FoodCatalog catalog,
        BlockPie baked,
        Item[] foodItems,
        Type dialogType,
        BindingFlags all,
        Action<bool, string> Require)
    {
        // 1. FoodCatalog indexed lookup equivalence & invalidation
        static bool ReferenceMatch(string code, string pattern)
            => pattern.EndsWith('*') ? code.AsSpan().StartsWith(pattern.AsSpan(0, pattern.Length - 1), StringComparison.Ordinal) : code == pattern;
        static FoodProfile? ReferenceFind(FoodCatalog cat, string code)
            => cat.Foods.Select((profile, index) => new { profile, index, score = profile.Codes
                    .Where(pattern => ReferenceMatch(code, pattern))
                    .Select(pattern => pattern.EndsWith('*') ? pattern.Length - 1 : 10000 + pattern.Length)
                    .DefaultIfEmpty(-1).Max() })
                .Where(x => x.score >= 0)
                .OrderByDescending(x => x.score).ThenBy(x => x.index)
                .Select(x => x.profile).FirstOrDefault();

        var probeCodes = new List<string>
        {
            "game:vegetable-onion",
            "game:dough-spelt",
            "game:fruit-pineapple",
            "game:fruit-blueberry",
            "game:fruit-unknown-modded",
            "game:meat-redmeat-raw",
            "game:meat-redmeat-cooked",
            "game:nonexistent-item",
            "bricklayers:claybrick-blue",
            "game:rock-granite"
        };
        foreach (var profile in catalog.Foods)
            foreach (var pattern in profile.Codes)
                probeCodes.Add(pattern.EndsWith('*') ? pattern[..^1] + "probe" : pattern);
        foreach (var excl in catalog.Exclusions.Keys)
            probeCodes.Add(excl.EndsWith('*') ? excl[..^1] + "probe" : excl);

        foreach (var code in probeCodes.Distinct(StringComparer.Ordinal))
        {
            var stack = new ItemStack(new Item { Code = new AssetLocation(code) });
            var expected = ReferenceFind(catalog, code);
            var actual = catalog.Find(stack);
            Require(ReferenceEquals(expected, actual), $"Indexed Find mismatch for {code}");
            var expectedExcl = catalog.Exclusions.Keys.Any(p => ReferenceMatch(code, p));
            Require(catalog.Excluded(code) == expectedExcl, $"Indexed Excluded mismatch for {code}");
        }

        // Verify replacement invalidation on Foods and mutation invalidation on Exclusions
        var replaced = new FoodCatalog
        {
            Foods = [new FoodProfile { Codes = ["test:custom-wild*"], Source = "short" },
                     new FoodProfile { Codes = ["test:custom-wild-long*"], Source = "long" },
                     new FoodProfile { Codes = ["test:custom-wild-long-exact"], Source = "exact" }]
        };
        Require(replaced.Find(new ItemStack(new Item { Code = new("test:custom-wild-foo") }))?.Source == "short", "Short wildcard failed");
        Require(replaced.Find(new ItemStack(new Item { Code = new("test:custom-wild-long-foo") }))?.Source == "long", "Longer wildcard must win");
        Require(replaced.Find(new ItemStack(new Item { Code = new("test:custom-wild-long-exact") }))?.Source == "exact", "Exact match must win over wildcard");
        replaced.Foods = [new FoodProfile { Codes = ["test:custom-wild-long-exact"], Source = "new-exact" }];
        Require(replaced.Find(new ItemStack(new Item { Code = new("test:custom-wild-long-exact") }))?.Source == "new-exact", "Replacing Foods array did not invalidate index");
        Require(!replaced.Excluded("test:excl-item"), "Unexpected exclusion");
        replaced.Exclusions["test:excl-*"] = "test";
        Require(replaced.Excluded("test:excl-item"), "Mutating Exclusions did not invalidate index");

        // 2. Pre-filter + batched pie recipes + progressive CatalogCache reuse/invalidation with 5,000 unrelated blocks
        var blocks = new Block[5001];
        blocks[0] = baked;
        for (var i = 1; i < blocks.Length; i++)
        {
            blocks[i] = new Block
            {
                Code = new AssetLocation("bricklayers:claybrick-" + i),
                BlockId = i + 10,
                CreativeInventoryTabs = ["general"],
                CollectibleBehaviors = []
            };
        }
        var perfBridge = (SeraphClientBridge)RuntimeHelpers.GetUninitializedObject(typeof(SeraphClientBridge));
        typeof(SeraphClientBridge).GetProperty("Foods", all)!.SetValue(perfBridge, catalog);

        var player = ((IClientWorldAccessor)world).Player;
        var recipes = new RecipeRegistrySystem();
        var loader = RoutingProxy.Make(typeof(IModLoader), (m, _) => m.Name == "GetModSystem"
            && m.GetGenericArguments()[0] == typeof(RecipeRegistrySystem) ? recipes : null);
        object? DefaultVal(MethodInfo m) => m.ReturnType == typeof(void) ? null : m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null;
        ICoreClientAPI perfApi = null!;
        var perfWorld = RoutingProxy.Make(typeof(IClientWorldAccessor), (m, a) => m.Name switch
        {
            "get_Api" => perfApi,
            "get_Items" => foodItems,
            "get_Blocks" => blocks,
            "get_Player" => player,
            "GetItem" => foodItems.FirstOrDefault(i => a![0] is int id ? i.ItemId == id : i.Code.Equals(a[0])),
            "GetBlock" => baked,
            _ => DefaultVal(m)
        });
        perfApi = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, a) => m.Name switch
        {
            "get_World" => perfWorld,
            "get_ModLoader" => loader,
            "get_Gui" => api.Gui,
            "get_Render" => api.Render,
            "get_Logger" => api.Logger,
            "get_Input" => api.Input,
            "get_ClassRegistry" => api.ClassRegistry,
            "get_LinkProtocols" => api.LinkProtocols,
            "get_Event" => api.Event,
            _ => DefaultVal(m)
        });
        foreach (var b in blocks) typeof(CollectibleObject).GetField("api", all)!.SetValue(b, perfApi);

        var loadingField = dialogType.GetField("loading", all)!;
        var entriesField = dialogType.GetField("entries", all)!;
        var continueMethod = dialogType.GetMethod("ContinueLoading", all)!;

        void Drain(GuiDialog d, int maxFrames = 200)
        {
            for (var frame = 0; frame < maxFrames && loadingField.GetValue(d) != null; frame++)
                continueMethod.Invoke(d, null);
        }

        Lang.ChangeLanguage("en");
        // Mid-load cancel must NOT populate NutritionCache
        using (var cancelled = new NutritionHandbookDialog(perfApi, perfBridge))
        {
            cancelled.TryOpen();
            Require(((IList)entriesField.GetValue(cancelled)!).Count == 0 && loadingField.GetValue(cancelled) != null,
                "Cold open enumerated registry synchronously.");
            cancelled.TryClose();
            Require(perfBridge.NutritionCache is null, "Closing mid-load cached a partial nutrition catalog.");
        }

        // Cold open + full drain
        var swCold = Stopwatch.StartNew();
        using var coldDialog = new NutritionHandbookDialog(perfApi, perfBridge);
        coldDialog.TryOpen();
        Drain(coldDialog);
        swCold.Stop();
        Require(loadingField.GetValue(coldDialog) == null, "Cold load did not finish within frame budget.");
        var coldEntries = (IList)entriesField.GetValue(coldDialog)!;
        var coldCount = coldEntries.Count;
        Require(coldCount == 10, $"Expected 10 mapped entries with 5000 unrelated blocks, got {coldCount}");
        var firstCache = perfBridge.NutritionCache;
        Require(firstCache is not null && firstCache.Locale == "en", "Cache was not populated after full cold load.");
        coldDialog.OnGuiClosed();
        Require(coldDialog.SingleComposer is null, "Closing cold dialog retained composer.");

        // Warm open: still progressive in ctor, reuses CatalogCache, finishes in 1 frame
        var swWarm = Stopwatch.StartNew();
        using var warmDialog = new NutritionHandbookDialog(perfApi, perfBridge);
        warmDialog.TryOpen();
        Require(((IList)entriesField.GetValue(warmDialog)!).Count == 0 && loadingField.GetValue(warmDialog) != null,
            "Warm open bypassed progressive loading contract.");
        continueMethod.Invoke(warmDialog, null);
        swWarm.Stop();
        Require(loadingField.GetValue(warmDialog) == null, "Warm cached load did not finish in 1 frame.");
        Require(ReferenceEquals(firstCache, perfBridge.NutritionCache), "Second open did not reuse CatalogCache.");
        var warmEntries = (IList)entriesField.GetValue(warmDialog)!;
        Require(warmEntries.Count == coldCount, "Cached open changed entry count.");
        warmDialog.OnGuiClosed();

        // Invalidate on locale switch
        Lang.ChangeLanguage("zh-cn");
        using var zhDialog = new NutritionHandbookDialog(perfApi, perfBridge);
        zhDialog.TryOpen();
        Drain(zhDialog);
        Require(!ReferenceEquals(firstCache, perfBridge.NutritionCache) && perfBridge.NutritionCache!.Locale == "zh-cn",
            "Locale change did not invalidate CatalogCache.");
        var zhCache = perfBridge.NutritionCache;
        zhDialog.OnGuiClosed();

        // Invalidate on Foods replacement
        var catalog2 = System.Text.Json.JsonSerializer.Deserialize<FoodCatalog>(
            File.ReadAllText("assets/vsslssmod/config/foods.json"))!;
        typeof(SeraphClientBridge).GetProperty("Foods", all)!.SetValue(perfBridge, catalog2);
        using var foodsDialog = new NutritionHandbookDialog(perfApi, perfBridge);
        foodsDialog.TryOpen();
        Drain(foodsDialog);
        Require(!ReferenceEquals(zhCache, perfBridge.NutritionCache) && ReferenceEquals(perfBridge.NutritionCache!.Foods, catalog2),
            "Replacing Foods did not invalidate CatalogCache.");
        foodsDialog.OnGuiClosed();

        // 3. Partial prewarm handoff + SortKey equivalence + pie MealComposition equivalence
        typeof(SeraphClientBridge).GetMethod("ResetNutritionCatalog", all)!.Invoke(perfBridge, null);
        Require(perfBridge.NutritionCache is null, "ResetNutritionCatalog did not clear NutritionCache.");
        var playerEntity = player.Entity;
        foreach (var sortLocale in new[] { "en", "zh-cn" })
        {
            Lang.ChangeLanguage(sortLocale);
            typeof(SeraphClientBridge).GetMethod("ResetNutritionCatalog", all)!.Invoke(perfBridge, null);
            var prewarmBuilder = perfBridge.GetOrCreateNutritionBuilder(perfApi, catalog2, playerEntity, sortLocale);
            Require(prewarmBuilder.MoveNext() && prewarmBuilder.MoveNext(), "Prewarm builder finished unexpectedly early.");
            Require(perfBridge.NutritionCache is null, "Partial prewarm must not publish NutritionCache.");

            using var adopted = new NutritionHandbookDialog(perfApi, perfBridge);
            adopted.TryOpen();
            Drain(adopted);
            Require(loadingField.GetValue(adopted) == null && perfBridge.NutritionCache is not null,
                "Dialog did not complete adopted prewarm builder.");
            var adoptedEntries = (IList)entriesField.GetValue(adopted)!;
            Require(adoptedEntries.Count == coldCount, $"Adopted prewarm changed entry count in {sortLocale}: {adoptedEntries.Count}");

            // Sort equivalence against StringComparer.CurrentCultureIgnoreCase
            var actualNames = perfBridge.NutritionCache!.AllEntries.Select(e => e.Entry.Name).ToArray();
            var expectedNames = actualNames.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            Require(actualNames.SequenceEqual(expectedNames), $"SortKey order differed from CurrentCultureIgnoreCase in {sortLocale}.");

            // Pie MealComposition equivalence (Energy, Water, Nutrients)
            var pieCount = 0;
            foreach (var cached in perfBridge.NutritionCache.AllEntries)
            {
                var stack = cached.Entry.Slot.Itemstack!;
                if (stack.Block is not BlockPie) continue;
                pieCount++;
                var refDose = catalog2.MealComposition((IWorldAccessor)perfWorld, stack, baked.GetNonEmptyContents((IWorldAccessor)perfWorld, stack), true);
                Require(Math.Abs(cached.Entry.Energy - refDose.EnergyKJ / 4) < 1e-6, "Pie slice energy mismatch.");
                Require(Math.Abs(cached.Entry.Water - refDose.WaterL / 4) < 1e-6, "Pie slice water mismatch.");
                for (var n = 0; n < refDose.Nutrients.Length; n++)
                {
                    Require(cached.Entry.Known[n] == refDose.Known[n], $"Pie slice Known[{n}] mismatch.");
                    Require(Math.Abs(cached.Entry.Nutrients[n] - refDose.Nutrients[n] / 4) < 1e-6, $"Pie slice Nutrients[{n}] mismatch.");
                }
            }
            Require(pieCount == 6, $"Expected 6 pie entries in equivalence check, got {pieCount}.");
            adopted.OnGuiClosed();
        }

        Console.WriteLine($"PASS catalog index equivalence/invalidation, pre-filter (5000 blocks), progressive cache reuse/invalidation, prewarm handoff, sort & pie equivalence; cold={swCold.Elapsed.TotalMilliseconds:F1}ms warm={swWarm.Elapsed.TotalMilliseconds:F1}ms");
    }
}
