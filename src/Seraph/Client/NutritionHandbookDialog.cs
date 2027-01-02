using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Seraph.Core.Framework;
using Seraph.Server;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace Seraph.Client;

/// <summary>Client catalogue using the same server-supplied portions as food consumption.</summary>
internal sealed class NutritionHandbookDialog : GuiDialog
{
    internal sealed record Entry(DummySlot Slot, string Name, KeyValuePair<string, string>[] Details, double Water,
        double Energy, double[] Nutrients, bool[] Known, bool Edible)
    {
        public string Code { get; } = Slot.Itemstack!.Collectible.Code.ToString();
    }
    internal sealed record CachedEntry(Entry Entry, ItemStack? SourceCrust, ItemStack? SourceFilling);
    internal sealed class CatalogCache(FoodCatalog foods, string locale, CachedEntry[] allEntries)
    {
        internal FoodCatalog Foods { get; } = foods;
        internal string Locale { get; } = locale;
        internal CachedEntry[] AllEntries { get; } = allEntries;
    }
    private static readonly string[] Categories = ["all", "water", "carbohydrate", "protein", "fat", "fiber", "electrolytes", "calcium", "iron", "zinc", "a", "c", "bcomplex"];
    private static readonly double[] HighlightColor = [1, .25, .25, 1];
    private readonly ICoreClientAPI api;
    private readonly List<Entry> entries = [];
    private IEnumerator<bool>? loading;
    private double guiScale;
    private int frameWidth, frameHeight;
    private string search = "", category = "all";
    private bool sortByContent;
    private bool edibleOnly = true;
    private GuiElementToggleButton? pressedSort;
    private double scroll, rowHeight;
    private int renderedStart = -1;
    private bool settingHeights;
    private Entry?[] rows = [];
    private string renderedCategory = "";
    private ElementBounds? content, clip;
    private Entry[] displayed = [];

    internal NutritionHandbookDialog(ICoreClientAPI api, SeraphClientBridge bridge) : base(api)
    {
        this.api = api;
        if (bridge.Foods is { } foods && api.World.Player?.Entity is { } player)
            loading = BuildEntries(bridge, foods, player);
        Compose();
    }

    public override string ToggleKeyCombinationCode => null!;
    public override bool PrefersUngrabbedMouse => true;
    public override bool UnregisterOnClose => true;
    // Keep this below the native handbook (0.2) so recipe pages remain on top.
    public override double DrawOrder => 0.15;
    public override void OnGuiClosed()
    {
        loading?.Dispose();
        loading = null;
        entries.Clear();
        displayed = [];
        rows = [];
        pressedSort = null;
        base.OnGuiClosed();
        ClearComposers();
    }

    // Mod stack providers and player knowledge must run on the game thread. Yield between
    // previews, including empty collectibles, so a large registry can span many frames.
    private void ContinueLoading()
    {
        if (loading is null) return;
        var start = Stopwatch.GetTimestamp();
        while (loading.MoveNext())
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2) return;
        loading.Dispose();
        loading = null;
        Filter();
    }

    private static readonly Comparer<SortKey> SortKeyComparer = Comparer<SortKey>.Create(SortKey.Compare);
    private const int PieRecipeBatchSize = 16;

    internal sealed class CatalogBuilder : IDisposable
    {
        private IEnumerator<bool>? iterator;
        internal FoodCatalog Foods { get; }
        internal string Locale { get; }
        internal CatalogCache? CompletedCache { get; private set; }
        internal bool IsCompleted => CompletedCache is not null || iterator is null;

        internal CatalogBuilder(ICoreClientAPI api, FoodCatalog foods, EntityPlayer player, string locale)
        {
            Foods = foods;
            Locale = locale;
            iterator = Build(api, foods, player, locale);
        }

        internal bool MoveNext()
        {
            if (iterator is null) return false;
            if (iterator.MoveNext()) return true;
            iterator.Dispose();
            iterator = null;
            return false;
        }

        public void Dispose()
        {
            iterator?.Dispose();
            iterator = null;
        }

        private IEnumerator<bool> Build(ICoreClientAPI api, FoodCatalog foods, EntityPlayer player, string locale)
        {
            var all = new List<CachedEntry>();
            var seen = new HashSet<(AssetLocation Code, string Attributes)>();
            var crusts = new List<ItemStack>();
            var fillings = new List<ItemStack>();
            var customNutrition = new Dictionary<Type, bool>();
            var skipped = 0;
            foreach (var collectible in api.World.Items.Cast<CollectibleObject>().Concat(api.World.Blocks))
            {
                if (collectible?.Code is null) continue;
                if (!CouldBeNutritionCandidate(collectible, foods, customNutrition))
                {
                    if ((++skipped & 255) == 0) yield return true;
                    continue;
                }
                yield return true;
                var piePart = collectible.Attributes?["inPieProperties"] is { Exists: true } pieAttr
                    ? pieAttr.AsObject<InPieProperties>() : null;
                foreach (var stack in SafePreviews(api, collectible.Code, PreviewStacks(collectible, api)))
                {
                    yield return true;
                    try
                    {
                        if (!seen.Add((stack.Collectible.Code, stack.Attributes.Count == 0 ? "" : stack.Attributes.ToJsonToken())))
                            continue;
                        AddEntry(api, foods, player, all, stack, sourceCrust: null, sourceFilling: null, knownContents: null);
                        var stackPiePart = ReferenceEquals(stack.Collectible, collectible)
                            ? piePart
                            : stack.ItemAttributes?["inPieProperties"] is { Exists: true } stackPieAttr
                                ? stackPieAttr.AsObject<InPieProperties>() : null;
                        if (stackPiePart?.PartType == EnumPiePartType.Crust) crusts.Add(stack);
                        if (stackPiePart?.PartType == EnumPiePartType.Filling) fillings.Add(stack);
                    }
                    catch (Exception ex) { api.Logger.Debug("[vsslssmod] Nutrition handbook skipped {0}: {1}", collectible.Code, ex.Message); }
                }
            }
            if (api.World.GetBlock(new AssetLocation("game:pie-perfect")) is BlockPie bakedPie && crusts.Count > 0 && fillings.Count > 0)
            {
                var matchedByFilling = new Dictionary<CollectibleObject, (CookingRecipe Recipe, CookingRecipeStack Option)>();
                for (var batchStart = 0; batchStart < fillings.Count; batchStart += PieRecipeBatchSize)
                {
                    yield return true;
                    var batchEnd = Math.Min(fillings.Count, batchStart + PieRecipeBatchSize);
                    var batchCount = batchEnd - batchStart;
                    var batchInput = new ItemStack[crusts.Count + batchCount];
                    crusts.CopyTo(batchInput, 0);
                    fillings.CopyTo(batchStart, batchInput, crusts.Count, batchCount);
                    matchedByFilling.Clear();
                    try
                    {
                        var recipes = BlockPie.GetHandbookRecipes(api, batchInput);
                        foreach (var recipe in recipes)
                        {
                            if (recipe.Ingredients is not { } ingredients) continue;
                            var fillingIngredient = ingredients.FirstOrDefault(i => i.Code == "filling");
                            if (fillingIngredient?.ValidStacks is null) continue;
                            foreach (var option in fillingIngredient.ValidStacks)
                            {
                                var collectible = option.ResolvedItemstack?.Collectible;
                                if (collectible is not null) matchedByFilling.TryAdd(collectible, (recipe, option));
                            }
                        }
                    }
                    catch (Exception ex) { api.Logger.Debug("[vsslssmod] Nutrition handbook skipped pie recipes: {0}", ex.Message); }
                    for (var i = batchStart; i < batchEnd; i++)
                    {
                        var filling = fillings[i];
                        if (!matchedByFilling.TryGetValue(filling.Collectible, out var match)) continue;
                        foreach (var pieEntry in SafePieEntries(api, filling.Collectible.Code, PiePreviewEntriesForRecipe(bakedPie, match.Recipe, match.Option, filling)))
                        {
                            yield return true;
                            AddEntry(api, foods, player, all, pieEntry.Pie, sourceCrust: pieEntry.SourceCrust, sourceFilling: filling, knownContents: pieEntry.Contents);
                        }
                    }
                }
            }
            var cachedAll = all.ToArray();
            var compareInfo = CultureInfo.CurrentCulture.CompareInfo;
            var keys = new SortKey[cachedAll.Length];
            for (var i = 0; i < cachedAll.Length; i++)
            {
                if ((i & 127) == 127) yield return true;
                keys[i] = compareInfo.GetSortKey(cachedAll[i].Entry.Name, CompareOptions.IgnoreCase);
            }
            yield return true;
            Array.Sort(keys, cachedAll, SortKeyComparer);
            CompletedCache = new CatalogCache(foods, locale, cachedAll);
        }

        private static void AddEntry(
            ICoreClientAPI api,
            FoodCatalog foods,
            EntityPlayer player,
            List<CachedEntry> all,
            ItemStack stack,
            ItemStack? sourceCrust,
            ItemStack? sourceFilling,
            ItemStack[]? knownContents)
        {
            try
            {
                var mealContents = knownContents;
                if (mealContents is null && stack.Block is BlockMeal mealBlock)
                    mealContents = mealBlock.GetContents(api.World, stack);
                var (dose, basis) = PreviewNutritionInternal(foods, api.World, player, stack, mealContents);
                if (!dose.Mapped) return;
                var values = new List<KeyValuePair<string, string>>
                {
                    new("", Lang.Get("vsslssmod:" + basis)),
                    new("water", Lang.Get("vsslssmod:food-water-only", N(dose.WaterL * 1000))),
                    new("energy", Lang.Get("vsslssmod:food-energy-only", N(dose.EnergyKJ / 4.184)))
                };
                for (var i = 0; i < Nutrients.All.Length; i++)
                    if (Nutrients.All[i].Id is not ("d" or "k") && dose.Known[i] && dose.Nutrients[i] > 0)
                        values.Add(new(Nutrients.All[i].Id, Lang.Get("vsslssmod:nutrient-short-" + Nutrients.All[i].Id) + " " + N(dose.Nutrients[i]) + " " + Nutrients.All[i].Unit));
                var inventory = new DummyInventory(api);
                inventory.OnAcquireTransitionSpeed += (_, _, _) => 0;
                var slot = new DummySlot(stack, inventory); inventory[0] = slot;
                var name = stack.GetName();
                if (stack.Block is BlockPie && mealContents is { Length: 6 } contents && contents[0] is { } crust)
                {
                    if (name.StartsWith("pie-single-", StringComparison.Ordinal) && contents[1] is { } filling)
                        name = Lang.Get("vsslssmod:nutrition-filled-pie", filling.GetName());
                    name += " · " + crust.GetName() + " · " + Lang.Get(contents[5] is null
                        ? "vsslssmod:nutrition-pie-open" : "vsslssmod:nutrition-pie-covered");
                }
                all.Add(new(new(slot, name, values.ToArray(), dose.WaterL, dose.EnergyKJ,
                    dose.Nutrients, dose.Known, IsEdibleInternal(slot, api.World, player, mealContents)), sourceCrust, sourceFilling));
            }
            catch (Exception ex) { api.Logger.Debug("[vsslssmod] Nutrition handbook skipped {0}: {1}", stack.Collectible.Code, ex.Message); }
        }
    }

    private static IEnumerable<ItemStack> SafePreviews(ICoreClientAPI api, AssetLocation code, IEnumerable<ItemStack> previews)
    {
        using var iterator = previews.GetEnumerator();
        while (true)
        {
            try { if (!iterator.MoveNext()) yield break; }
            catch (Exception ex)
            {
                api.Logger.Debug("[vsslssmod] Nutrition handbook skipped {0}: {1}", code, ex.Message);
                yield break;
            }
            yield return iterator.Current;
        }
    }

    private static IEnumerable<(ItemStack Pie, ItemStack[] Contents, ItemStack SourceCrust)> SafePieEntries(
        ICoreClientAPI api,
        AssetLocation code,
        IEnumerable<(ItemStack Pie, ItemStack[] Contents, ItemStack SourceCrust)> previews)
    {
        using var iterator = previews.GetEnumerator();
        while (true)
        {
            try { if (!iterator.MoveNext()) yield break; }
            catch (Exception ex)
            {
                api.Logger.Debug("[vsslssmod] Nutrition handbook skipped {0}: {1}", code, ex.Message);
                yield break;
            }
            yield return iterator.Current;
        }
    }

    private static bool HasCustomNutrition(Type type, Dictionary<Type, bool> cache)
    {
        if (cache.TryGetValue(type, out var custom)) return custom;
        var method = type.GetMethod(nameof(CollectibleObject.GetNutritionProperties),
            BindingFlags.Instance | BindingFlags.Public, null,
            [typeof(IWorldAccessor), typeof(ItemStack), typeof(Vintagestory.API.Common.Entities.Entity)], null);
        custom = method is not null && method.DeclaringType != typeof(CollectibleObject);
        cache[type] = custom;
        return custom;
    }

    private static bool CouldBeNutritionCandidate(CollectibleObject collectible, FoodCatalog foods, Dictionary<Type, bool> customNutrition)
    {
        if (collectible is BlockMeal or BlockLiquidContainerBase) return true;
        if (collectible.NutritionProps is not null) return true;
        if (collectible.Attributes is { } attrs
            && (attrs["waterTightContainerProps"].Exists || attrs["inPieProperties"].Exists)) return true;
        if (foods.MatchesCode(collectible.Code.ToString())) return true;
        return HasCustomNutrition(collectible.GetType(), customNutrition);
    }

    private IEnumerator<bool> BuildEntries(SeraphClientBridge bridge, FoodCatalog foods, EntityPlayer player)
    {
        var locale = Lang.CurrentLocale;
        var filterKnowledge = FoodKnowledgeCompatibility.HasMod
            && player.Player?.WorldData?.CurrentGameMode == EnumGameMode.Survival;
        var cache = bridge.NutritionCache;
        var isWarmHit = cache is not null && ReferenceEquals(cache.Foods, foods) && cache.Locale == locale;
        if (!isWarmHit)
        {
            cache = null;
            var builder = bridge.GetOrCreateNutritionBuilder(api, foods, player, locale);
            try
            {
                while (builder.MoveNext())
                    yield return true;
                cache = builder.CompletedCache;
                if (cache is not null)
                    bridge.CompleteNutritionBuilder(builder, cache);
            }
            finally
            {
                if (cache is null)
                    bridge.ReleaseNutritionBuilder(builder);
            }
        }
        else
        {
            yield return true;
        }
        if (cache is null) yield break;

        var cached = cache.AllEntries;
        if (!filterKnowledge)
        {
            entries.EnsureCapacity(cached.Length);
            for (var i = 0; i < cached.Length; i++)
                entries.Add(cached[i].Entry);
        }
        else
        {
            var knownMemo = new Dictionary<CollectibleObject, bool>();
            for (var i = 0; i < cached.Length; i++)
            {
                if ((i & 255) == 255) yield return true;
                var item = cached[i];
                if (IsCachedEntryKnown(player, item, knownMemo))
                    entries.Add(item.Entry);
            }
        }
        yield return true;
    }

    private static bool IsCachedEntryKnown(EntityPlayer player, CachedEntry item, Dictionary<CollectibleObject, bool> memo)
        => FoodKnowledgeCompatibility.IsKnownToPlayer(player, item.Entry.Slot.Itemstack!, memo)
            && (item.SourceCrust is null || FoodKnowledgeCompatibility.IsKnownToPlayer(player, item.SourceCrust, memo))
            && (item.SourceFilling is null || FoodKnowledgeCompatibility.IsKnownToPlayer(player, item.SourceFilling, memo));

    private void Compose()
    {
        pressedSort = null;
        guiScale = Math.Max(.25, RuntimeEnv.GUIScale);
        frameWidth = api.Render.FrameWidth; frameHeight = api.Render.FrameHeight;
        var height = Math.Clamp(frameHeight / guiScale - 32, 300, 660);
        var tabHeight = Math.Min(25, (height - 58 - (Categories.Length - 1) * 2) / Categories.Length);
        var tabFont = CairoFont.WhiteDetailText().WithFontSize((float)Math.Min(14, tabHeight - 3));
        var tabs = Categories.Select(id => new GuiTab { Name = Lang.Get("vsslssmod:nutrition-category-" + id) }).ToArray();
        var tabWidth = Math.Ceiling(tabs.Max(tab => tabFont.GetTextExtents(tab.Name).Width) / guiScale) + 14;
        var width = Math.Clamp(frameWidth / guiScale - 32, 420, 920) - tabWidth;
        var sortFont = CairoFont.WhiteDetailText();
        var sortWidth = Math.Max(64, Math.Ceiling(new[] { "nutrition-sort-content", "nutrition-sort-name", "nutrition-edible" }.Max(key =>
            sortFont.GetTextExtents(Lang.Get("vsslssmod:" + key)).Width) / guiScale) + 14);
        var title = Lang.Get("vsslssmod:nutrition-handbook-title");
        var titleFont = CairoFont.WhiteSmallText();
        titleFont.UnscaledFontsize *= Math.Min(1, Math.Max(1, width - 82 - 3 * sortWidth - 28) * guiScale
            / Math.Max(1, titleFont.GetTextExtents(title).Width));
        var controlsRight = width - 82;
        const double top = 82;
        var visibleHeight = height - top - 42;
        const double listX = 16;
        var listWidth = width - listX - 48;
        var textWidth = listWidth - 62;
        var font = CairoFont.WhiteSmallText();
        rowHeight = 84;
        rows = new Entry?[(int)Math.Ceiling(visibleHeight / rowHeight) + 1];
        // Include the external tabs when centering the complete window on screen.
        var root = ElementStdBounds.AutosizedMainDialog.WithFixedSize(width, height)
            .WithFixedAlignmentOffset(tabWidth / 2, 0);
        var composer = api.Gui.CreateCompo("vsslssmod-nutrition-handbook", root)
            .AddShadedDialogBG(ElementBounds.Fill)
            .AddDialogTitleBar(title, () => TryClose(), titleFont)
            .AddTextInput(ElementBounds.Fixed(16, 42, width - 32, 30), value => { search = value.Trim(); Filter(); }, CairoFont.TextInput(), "nutrition-search");
        composer.AddToggleButton(Lang.Get("vsslssmod:nutrition-sort-content"), sortFont, _ => Sort(true),
                ElementBounds.Fixed(controlsRight - 3 * sortWidth - 8, 4, sortWidth, 22), "nutrition-sort-content")
            .AddToggleButton(Lang.Get("vsslssmod:nutrition-sort-name"), sortFont.Clone(), _ => Sort(false),
                ElementBounds.Fixed(controlsRight - 2 * sortWidth - 4, 4, sortWidth, 22), "nutrition-sort-name")
            .AddToggleButton(Lang.Get("vsslssmod:nutrition-edible"), sortFont.Clone(), value => { edibleOnly = value; Filter(); },
                ElementBounds.Fixed(controlsRight - sortWidth, 4, sortWidth, 22), "nutrition-edible");
        composer.AddInteractiveElement(new CategoryTabs(api, tabs, tabFont,
            ElementBounds.Fixed(-tabWidth, 42, tabWidth, height - 58), tabHeight,
            (index, _) => { category = Categories[index]; Filter(); }), "nutrition-categories");
        clip = ElementBounds.Fixed(listX, top, listWidth, visibleHeight);
        content = ElementBounds.Fixed(0, 0, listWidth, visibleHeight);
        composer.BeginClip(clip).BeginChildElements(content);
        for (var i = 0; i < rows.Length; i++)
        {
            var rowIndex = i;
            composer.AddInteractiveElement(new NutritionItemSlot(api, ElementBounds.Fixed(2, i * rowHeight + 5, 48, 48),
                () => rows[rowIndex]?.Slot, OpenRecipe), "food-slot-" + i);
            composer.AddDynamicText("", font, ElementBounds.Fixed(60, i * rowHeight + 3, textWidth, 24), "food-name-" + i);
            composer.AddRichtext([], ElementBounds.Fixed(60, i * rowHeight + 31, textWidth, 44), "food-nutrients-" + i);
        }
        composer.EndChildElements().EndClip()
            .AddVerticalScrollbar(ScrollTo,
                ElementBounds.Fixed(listX + listWidth + 6, top, 14, visibleHeight), "nutrition-scroll")
            .AddDynamicText("", font, ElementBounds.Fixed(listX, height - 35, listWidth, 25), "nutrition-count");
        SingleComposer = composer.Compose();
        SingleComposer.GetTextInput("nutrition-search").SetPlaceHolderText(Lang.Get("vsslssmod:nutrition-handbook-search"));
        if (search.Length > 0) SingleComposer.GetTextInput("nutrition-search").SetValue(search);
        Filter();
    }

    private void Filter()
    {
        if (SingleComposer is null || clip is null) return;
        SingleComposer.GetToggleButton("nutrition-sort-content").SetValue(sortByContent);
        SingleComposer.GetToggleButton("nutrition-sort-name").SetValue(!sortByContent);
        SingleComposer.GetToggleButton("nutrition-edible").SetValue(edibleOnly);
        SingleComposer.GetVerticalTab("nutrition-categories").SetValue(Array.IndexOf(Categories, category), false);
        if (loading is not null)
        {
            SingleComposer.GetDynamicText("nutrition-count").SetNewText(Lang.Get("vsslssmod:nutrition-loading"));
            return;
        }
        var index = Array.FindIndex(Nutrients.All, n => n.Id == category);
        var pieSearch = search.Replace("派", "馅饼", StringComparison.Ordinal);
        var matches = entries.Where(entry =>
            (!edibleOnly || entry.Edible)
            && (search.Length == 0 || entry.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || pieSearch != search && entry.Slot.Itemstack!.Block is BlockPie && entry.Name.Contains(pieSearch, StringComparison.CurrentCultureIgnoreCase)
                || entry.Code.Contains(search, StringComparison.OrdinalIgnoreCase))
            && (category == "all" || category == "water" && entry.Water > 0
                || index >= 0 && entry.Known[index] && entry.Nutrients[index] > 0));
        displayed = (sortByContent
            ? matches.OrderByDescending(entry => category == "water" ? entry.Water
                : index >= 0 ? entry.Nutrients[index] : entry.Energy)
            : matches).ToArray();
        scroll = 0; renderedStart = -1;
        SingleComposer.GetDynamicText("nutrition-count").SetNewText(Lang.Get("vsslssmod:nutrition-count", displayed.Length));
        RefreshRows();
    }

    private void Sort(bool byContent) { sortByContent = byContent; Filter(); }

    public override void OnMouseDown(MouseEvent args)
    {
        // These controls share the title bar; consume their clicks before movable-window dragging.
        foreach (var key in new[] { "nutrition-sort-content", "nutrition-sort-name", "nutrition-edible" })
        {
            var button = SingleComposer?.GetToggleButton(key);
            if (button?.IsPositionInside(args.X, args.Y) != true) continue;
            pressedSort = button;
            button.OnMouseDownOnElement(api, args);
            args.Handled = true;
            return;
        }
        base.OnMouseDown(args);
    }

    public override void OnMouseUp(MouseEvent args)
    {
        if (pressedSort is { } button)
        {
            pressedSort = null;
            button.OnMouseUp(api, args);
            args.Handled = true;
            return;
        }
        base.OnMouseUp(args);
    }

    private void ScrollTo(float value)
    {
        // SetHeights invokes this callback while the row positions are being updated.
        if (settingHeights) return;
        scroll = value / guiScale;
        RefreshRows();
    }

    private void RefreshRows()
    {
        if (SingleComposer is null || clip is null || content is null) return;
        scroll = Math.Clamp(scroll, 0, Math.Max(0, displayed.Length * rowHeight - clip.fixedHeight));
        var start = (int)(scroll / rowHeight);
        var offset = scroll - start * rowHeight;
        if (renderedStart != start)
        {
            // A ring of slots keeps the textures of rows that stay in view. Use their actual
            // wrapped heights instead of composing every food in the registry for measurement.
            var previousHeight = rowHeight;
            BindRows(start);
            if (renderedStart < 0 || rowHeight != previousHeight)
            {
                // Preserve the top food when a longer translation increases the row height.
                scroll = start * rowHeight + offset;
                var scrollbar = SingleComposer.GetScrollbar("nutrition-scroll");
                settingHeights = true;
                try
                {
                    var totalHeight = Math.Max(clip.fixedHeight, displayed.Length * rowHeight);
                    scrollbar.SetHeights((float)(clip.fixedHeight * guiScale), (float)(totalHeight * guiScale));
                    scrollbar.CurrentYPosition = (float)(scroll * guiScale);
                }
                finally { settingHeights = false; }
            }
            renderedStart = start;
            renderedCategory = category;
        }
        content.fixedY = -offset;
        content.CalcWorldBounds();
    }

    private void BindRows(int start)
    {
        for (var index = start; index < start + rows.Length; index++)
        {
            var slot = index % rows.Length;
            var entry = index < displayed.Length ? displayed[index] : null;
            if (ReferenceEquals(rows[slot], entry) && renderedCategory == category) continue;
            rows[slot] = entry;
            var name = SingleComposer.GetDynamicText("food-name-" + slot);
            var summary = SingleComposer.GetRichtext("food-nutrients-" + slot);
            name.SetNewText(entry?.Name ?? "", autoHeight: true);
            summary.SetNewText(entry is null ? [] : SummaryComponents(entry, CairoFont.WhiteSmallText()));
            rowHeight = Math.Max(rowHeight, Math.Ceiling(name.Bounds.fixedHeight + summary.Bounds.fixedHeight + 20));
        }
        for (var row = 0; row < rows.Length; row++)
        {
            var slot = (start + row) % rows.Length;
            var y = row * rowHeight;
            SingleComposer.GetElement("food-slot-" + slot).Bounds.fixedY = y + 5;
            var name = SingleComposer.GetDynamicText("food-name-" + slot).Bounds;
            name.fixedY = y + 3;
            SingleComposer.GetRichtext("food-nutrients-" + slot).Bounds.fixedY = y + name.fixedHeight + 7;
        }
    }

    // Null/empty means excluded from the native handbook (including obsolete mod items).
    internal static IEnumerable<ItemStack> PreviewStacks(CollectibleObject collectible, ICoreClientAPI api)
    {
        foreach (var stack in collectible.GetHandBookStacks(api) ?? []) yield return stack.Clone();
    }

    private static bool HasNonEmpty(ItemStack[]? contents)
    {
        if (contents is null) return false;
        for (var i = 0; i < contents.Length; i++)
            if (contents[i] is not null) return true;
        return false;
    }

    internal static bool IsEdible(ItemSlot slot, IWorldAccessor world, EntityPlayer player)
        => IsEdibleInternal(slot, world, player, knownContents: null);

    private static bool IsEdibleInternal(ItemSlot slot, IWorldAccessor world, EntityPlayer player, ItemStack[]? knownContents)
    {
        if (slot.Itemstack is not { } stack) return false;
        if (stack.Block is BlockMeal meal)
        {
            var servings = FoodCatalog.MealServings(meal, world, stack);
            var hasContents = knownContents is not null
                ? HasNonEmpty(knownContents)
                : meal.GetNonEmptyContents(world, stack).Length > 0;
            return float.IsFinite(servings) && servings > 0 && hasContents
                && (meal is not BlockPie pie || stack.Attributes.GetAsInt("pieSize") == 1 && pie.State != "raw");
        }
        if (stack.Block is BlockLiquidContainerBase container && !container.IsEmpty(stack))
            return container.CanDrinkFrom && container.GetNutritionPropertiesPerLitre(world, stack, player) is not null;
        // Liquid portions are listed per litre and consumed from a suitable drinking vessel.
        if (BlockLiquidContainerBase.GetContainableProps(stack) is { } liquid)
            return float.IsFinite(liquid.ItemsPerLitre) && liquid.ItemsPerLitre > 0
                && (liquid.NutritionPropsPerLitre is not null || World.WaterQuality.IsWater(stack)
                    || stack.Collectible.GetNutritionProperties(world, stack, player) is not null);
        return stack.Collectible.GetNutritionProperties(world, stack, player) is not null;
    }

    internal static (FoodDose Dose, string Basis) PreviewNutrition(FoodCatalog foods, IWorldAccessor world,
        EntityPlayer player, ItemStack stack)
        => PreviewNutritionInternal(foods, world, player, stack, knownContents: null);

    private static (FoodDose Dose, string Basis) PreviewNutritionInternal(FoodCatalog foods, IWorldAccessor world,
        EntityPlayer player, ItemStack stack, ItemStack[]? knownContents)
    {
        if (stack.Block is BlockMeal meal)
        {
            var servings = FoodCatalog.MealServings(meal, world, stack);
            var contents = knownContents ?? meal.GetNonEmptyContents(world, stack);
            var dose = new FoodDose();
            if (float.IsFinite(servings) && servings > 0 && HasNonEmpty(contents))
                dose.Add(foods.MealComposition(world, stack, contents,
                    world.Api.GetCookingRecipe(stack.Attributes.GetString("recipeCode")) is null),
                    Math.Min(stack.Block is BlockPie ? .25 : 1, servings));
            return (dose, stack.Block is BlockPie ? "nutrition-per-pie-slice" : "nutrition-per-portion");
        }
        if (stack.Block is BlockLiquidContainerBase container)
        {
            var liquid = container.GetContent(stack);
            var props = liquid is null ? null : BlockLiquidContainerBase.GetContainableProps(liquid);
            return (props is { ItemsPerLitre: > 0 } && float.IsFinite(props.ItemsPerLitre)
                ? foods.Composition(liquid!, 1, true, world, player) : new FoodDose(), "nutrition-per-litre");
        }
        var litres = BlockLiquidContainerBase.GetContainableProps(stack) is { ItemsPerLitre: > 0 };
        return (foods.Composition(stack, 1, litres, world, player), litres ? "nutrition-per-litre" : "nutrition-per-portion");
    }

    internal static IEnumerable<ItemStack> PiePreviews(ICoreClientAPI api, BlockPie block,
        List<ItemStack> crusts, ItemStack filling)
    {
        // The native handbook lists pies by recipe page. Show baked single-filling slices with each dough.
        var recipes = BlockPie.GetHandbookRecipes(api, [.. crusts, filling]);
        foreach (var recipe in recipes)
        {
            if (recipe.Ingredients is not { } ingredients) continue;
            var fillingOption = ingredients.First(i => i.Code == "filling").ValidStacks
                .FirstOrDefault(option => option.ResolvedItemstack?.Collectible == filling.Collectible);
            if (fillingOption is null) continue;
            foreach (var entry in PiePreviewEntriesForRecipe(block, recipe, fillingOption, filling))
                yield return entry.Pie;
            yield break; // A filling can appear on several equivalent native recipe pages.
        }
    }

    private static IEnumerable<(ItemStack Pie, ItemStack[] Contents, ItemStack SourceCrust)> PiePreviewEntriesForRecipe(
        BlockPie block, CookingRecipe recipe, CookingRecipeStack fillingOption, ItemStack filling)
    {
        if (recipe.Ingredients is not { } ingredients) yield break;
        var doughs = ingredients.First(i => i.Code == "dough").ValidStacks;
        var crustStacks = ingredients.First(i => i.Code == "crust").ValidStacks;
        var page = "handbook-mealrecipe-" + recipe.Code + "-pie";
        foreach (var dough in doughs)
        {
            var bottom = dough.ResolvedItemstack!.Clone();
            bottom.StackSize = dough.StackSize;
            var portion = filling.Clone();
            portion.StackSize = fillingOption.StackSize;
            var pie = new ItemStack(block);
            ItemStack[] openContents = [bottom, portion, portion, portion, portion, null!];
            block.SetContents(pie, openContents);
            pie.Attributes.SetInt("pieSize", 1);
            pie.Attributes.SetFloat("quantityServings", .25f);
            pie.Attributes.SetInt("bakeLevel", 2);
            pie.TempAttributes.SetString("nutritionRecipePage", page);
            yield return (pie, openContents, bottom);

            var top = crustStacks.FirstOrDefault(option => option.ResolvedItemstack?.Collectible == bottom.Collectible);
            if (top is null) continue;
            var topStack = bottom.Clone();
            topStack.StackSize = top.StackSize;
            var covered = new ItemStack(block);
            ItemStack[] coveredContents = [bottom, portion, portion, portion, portion, topStack];
            block.SetContents(covered, coveredContents);
            covered.Attributes.SetInt("pieSize", 1);
            covered.Attributes.SetFloat("quantityServings", .25f);
            covered.Attributes.SetInt("bakeLevel", 2);
            covered.TempAttributes.SetString("nutritionRecipePage", page);
            yield return (covered, coveredContents, bottom);
        }
    }

    private RichTextComponentBase[] SummaryComponents(Entry entry, CairoFont font)
    {
        var result = new List<RichTextComponentBase>(entry.Details.Length * 2);
        CairoFont? boldFont = null;
        foreach (var detail in entry.Details)
        {
            if (result.Count > 0) result.Add(new RichTextComponent(api, " · ", font));
            var valueFont = font;
            if (detail.Key == category)
            {
                boldFont ??= CreateBoldHighlightFont(font);
                valueFont = boldFont;
            }
            result.Add(new RichTextComponent(api, detail.Value, valueFont));
        }
        return result.ToArray();
    }

    private static CairoFont CreateBoldHighlightFont(CairoFont font)
    {
        var clone = font.Clone();
        clone.FontWeight = Cairo.FontWeight.Bold;
        clone.Color = HighlightColor;
        return clone;
    }

    private void OpenRecipe(ItemStack stack)
    {
        if (api.LinkProtocols?.TryGetValue("handbook", out var open) != true || open is null) return;
        var page = stack.TempAttributes.GetString("nutritionRecipePage")
            ?? stack.Collectible.GetCollectibleInterface<IHandBookPageCodeProvider>()?.HandbookPageCodeForStack(api.World, stack)
            ?? GuiHandbookItemStackPage.PageCodeForStack(stack);
        // Defer navigation until the mouse event has finished traversing this composer.
        api.Event.EnqueueMainThreadTask(() =>
        {
            open(new LinkTextComponent("handbook://" + page));
        }, "vsslssmod-nutrition-recipe");
    }

    public override void OnRenderGUI(float deltaTime)
    {
        if (!IsOpened()) return;
        if (frameWidth != api.Render.FrameWidth || frameHeight != api.Render.FrameHeight || Math.Abs(guiScale - RuntimeEnv.GUIScale) > .001)
        { ClearComposers(); Compose(); }
        ContinueLoading();
        base.OnRenderGUI(deltaTime);
    }

    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed class CategoryTabs : GuiElementVerticalTabs
    {
        internal CategoryTabs(ICoreClientAPI api, GuiTab[] tabs, CairoFont font, ElementBounds bounds,
            double height, Action<int, GuiTab> clicked) : base(api, tabs, font, font.Clone(), bounds, clicked)
        {
            unscaledTabHeight = height;
            unscaledTabSpacing = 2;
        }
    }
}
