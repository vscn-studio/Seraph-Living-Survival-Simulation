using System.Diagnostics;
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
    private delegate bool PinyinContains(ReadOnlySpan<char> text, ReadOnlySpan<char> search);

    internal sealed record Entry(ItemStack Stack, string Name, string Basis, FoodDose Dose, bool Edible)
    {
        public string Code { get; } = Stack.Collectible.Code.ToString();
    }
    private static readonly string[] Categories = ["all", "water", "carbohydrate", "protein", "fat", "fiber", "electrolytes", "calcium", "iron", "zinc", "a", "c", "bcomplex"];
    private readonly ICoreClientAPI api;
    private PinyinContains? pinyin;
    private readonly List<Entry> entries = [];
    private IEnumerator<bool>? loading;
    private double guiScale;
    private int frameWidth, frameHeight;
    private string search = "", category = "all";
    private bool sortByContent;
    private bool edibleOnly = true;
    private GuiElementToggleButton? pressedSort;
    private NutritionItemGrid? grid;

    internal NutritionHandbookDialog(ICoreClientAPI api, SeraphClientBridge bridge) : base(api)
    {
        this.api = api;
        pinyin = BindPinyin(api);
        if (bridge.Foods is { } foods && api.World.Player?.Entity is { } player)
            loading = BuildEntries(foods, player);
        Compose();
    }

    // Reuse the optional client mod's configured matcher and query cache. Binding once
    // avoids reflection and full item-description generation while typing.
    private static PinyinContains? BindPinyin(ICoreClientAPI api)
    {
        try
        {
            var system = api.ModLoader.GetModSystem("PinyinSearch.PinyinSearchModSystem");
            var matcher = system?.GetType().GetProperty("Matcher")?.GetValue(null);
            return matcher?.GetType().GetMethod("Contains", [typeof(ReadOnlySpan<char>), typeof(ReadOnlySpan<char>)])
                ?.CreateDelegate<PinyinContains>(matcher);
        }
        catch (Exception ex)
        {
            api.Logger.Warning("[vsslssmod] Pinyin Search unavailable: {0}", ex.GetBaseException().Message);
            return null;
        }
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
        grid = null;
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

    private IEnumerable<ItemStack> SafePreviews(AssetLocation code, IEnumerable<ItemStack> previews)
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

    private IEnumerator<bool> BuildEntries(FoodCatalog foods, EntityPlayer player)
    {
        var seen = new HashSet<(AssetLocation Code, string Attributes)>();
        var crusts = new List<ItemStack>();
        var fillings = new List<ItemStack>();
        foreach (var collectible in api.World.Items.Cast<CollectibleObject>().Concat(api.World.Blocks))
        {
            yield return true;
            if (collectible?.Code is null) continue;
            foreach (var stack in SafePreviews(collectible.Code, PreviewStacks(collectible, api)))
            {
                yield return true;
                try
                {
                    if (!seen.Add((stack.Collectible.Code, stack.Attributes.Count == 0 ? "" : stack.Attributes.ToJsonToken()))
                        || !FoodKnowledgeCompatibility.IsKnownToPlayer(player, stack)) continue;
                    AddEntry(stack);
                    var part = stack.ItemAttributes?["inPieProperties"].AsObject<InPieProperties>();
                    if (part?.PartType == EnumPiePartType.Crust) crusts.Add(stack);
                    if (part?.PartType == EnumPiePartType.Filling) fillings.Add(stack);
                }
                catch (Exception ex) { api.Logger.Debug("[vsslssmod] Nutrition handbook skipped {0}: {1}", collectible.Code, ex.Message); }
            }
        }
        if (api.World.GetBlock(new AssetLocation("game:pie-perfect")) is BlockPie bakedPie && crusts.Count > 0)
        {
            foreach (var filling in fillings)
            {
                foreach (var pie in SafePreviews(filling.Collectible.Code, PiePreviews(api, bakedPie, crusts, filling)))
                {
                    yield return true;
                    if (FoodKnowledgeCompatibility.IsKnownToPlayer(player, pie)) AddEntry(pie);
                }
            }
        }
        var byName = StringComparer.CurrentCultureIgnoreCase;
        entries.Sort((a, b) => byName.Compare(a.Name, b.Name));

        void AddEntry(ItemStack stack)
        {
            try
            {
                var (dose, basis) = PreviewNutrition(foods, api.World, player, stack);
                if (!dose.Mapped) return;
                var name = stack.GetName();
                if (stack.Block is BlockPie pie && pie.GetContents(api.World, stack) is { Length: 6 } contents && contents[0] is { } crust)
                {
                    if (name.StartsWith("pie-single-", StringComparison.Ordinal) && contents[1] is { } filling)
                        name = Lang.Get("vsslssmod:nutrition-filled-pie", filling.GetName());
                    name += " · " + crust.GetName() + " · " + Lang.Get(contents[5] is null
                        ? "vsslssmod:nutrition-pie-open" : "vsslssmod:nutrition-pie-covered");
                }
                entries.Add(new(stack, name, basis, dose, IsEdible(stack, api.World, player)));
            }
            catch (Exception ex) { api.Logger.Debug("[vsslssmod] Nutrition handbook skipped {0}: {1}", stack.Collectible.Code, ex.Message); }
        }
    }

    private void Compose()
    {
        pressedSort = null;
        guiScale = Math.Max(.25, RuntimeEnv.GUIScale);
        frameWidth = api.Render.FrameWidth; frameHeight = api.Render.FrameHeight;
        var padding = GuiStyle.ElementToDialogPadding;
        var gap = GuiElementItemSlotGridBase.unscaledSlotPadding;
        var pitch = GuiElementPassiveItemSlot.unscaledSlotSize + gap;
        // Fit the creative inventory's 15 by 9 grid, reducing it by whole slots on small screens.
        var top = padding + 70;
        var frame = top + padding + gap + 6;
        var visibleRows = Math.Clamp((int)((frameHeight / guiScale - 32 - frame) / pitch), 4, 9);
        var height = frame + visibleRows * pitch;
        var tabHeight = Math.Min(25, (height - 58 - (Categories.Length - 1) * 2) / Categories.Length);
        var tabFont = CairoFont.WhiteDetailText().WithFontSize((float)Math.Min(14, tabHeight - 3));
        var tabs = Categories.Select(id => new GuiTab { Name = Lang.Get("vsslssmod:nutrition-category-" + id) }).ToArray();
        var tabWidth = Math.Ceiling(tabs.Max(tab => tabFont.GetTextExtents(tab.Name).Width) / guiScale) + 14;
        var margins = 2 * padding + 31 + gap + 12;
        var columns = Math.Clamp((int)((frameWidth / guiScale - 32 - tabWidth - margins) / pitch), 6, 15);
        var width = columns * pitch + margins;
        var sortFont = CairoFont.WhiteDetailText();
        var sortWidth = Math.Max(64, Math.Ceiling(new[] { "nutrition-sort-content", "nutrition-sort-name", "nutrition-edible" }.Max(key =>
            sortFont.GetTextExtents(Lang.Get("vsslssmod:" + key)).Width) / guiScale) + 14);
        var title = Lang.Get("vsslssmod:nutrition-handbook-title");
        var titleFont = CairoFont.WhiteSmallText();
        titleFont.UnscaledFontsize *= Math.Min(1, Math.Max(1, width - 82 - 3 * sortWidth - 28) * guiScale
            / Math.Max(1, titleFont.GetTextExtents(title).Width));
        var controlsRight = width - 82;
        var searchWidth = Math.Min(250, (width - 2 * padding - 31) * .6);
        var viewport = ElementStdBounds.SlotGrid(EnumDialogArea.None, padding + 6, top + 3, columns, visibleRows)
            .FixedGrow(gap, gap);
        var inset = ElementBounds.Fixed(padding, top, viewport.fixedWidth + 12, viewport.fixedHeight + 6);
        grid = new NutritionItemGrid(api, columns, visibleRows, OpenRecipe);
        // Include the external tabs when centering the complete window on screen.
        var root = ElementBounds.Fixed(0, 0, width, height).WithAlignment(EnumDialogArea.CenterMiddle)
            .WithFixedAlignmentOffset(tabWidth / 2, 0);
        var composer = api.Gui.CreateCompo("vsslssmod-nutrition-handbook", root)
            .AddShadedDialogBG(ElementBounds.Fill)
            .AddDialogTitleBar(title, () => TryClose(), titleFont)
            .AddTextInput(ElementBounds.Fixed(padding, 45, searchWidth, 30), value => { search = value.Trim(); Filter(); },
                CairoFont.TextInput(), "nutrition-search")
            .AddDynamicText("", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Right),
                ElementBounds.Fixed(padding + searchWidth + 8, 52, inset.fixedWidth - searchWidth - 8, 26), "nutrition-count");
        composer.AddToggleButton(Lang.Get("vsslssmod:nutrition-sort-content"), sortFont, _ => Sort(true),
                ElementBounds.Fixed(controlsRight - 3 * sortWidth - 8, 4, sortWidth, 22), "nutrition-sort-content")
            .AddToggleButton(Lang.Get("vsslssmod:nutrition-sort-name"), sortFont.Clone(), _ => Sort(false),
                ElementBounds.Fixed(controlsRight - 2 * sortWidth - 4, 4, sortWidth, 22), "nutrition-sort-name")
            .AddToggleButton(Lang.Get("vsslssmod:nutrition-edible"), sortFont.Clone(), value => { edibleOnly = value; Filter(); },
                ElementBounds.Fixed(controlsRight - sortWidth, 4, sortWidth, 22), "nutrition-edible");
        composer.AddInteractiveElement(new CategoryTabs(api, tabs, tabFont,
            ElementBounds.Fixed(-tabWidth, 42, tabWidth, height - 58), tabHeight,
            (index, _) => { category = Categories[index]; Filter(); }), "nutrition-categories");
        composer.AddInset(inset, 3)
            .BeginClip(viewport)
            .AddInteractiveElement(grid, "nutrition-grid")
            .EndClip()
            .AddVerticalScrollbar(grid.ScrollTo, ElementStdBounds.VerticalScrollbar(inset), "nutrition-scroll");
        SingleComposer = composer.Compose();
        SingleComposer.GetTextInput("nutrition-search").SetPlaceHolderText(Lang.Get(pinyin is null
            ? "vsslssmod:nutrition-handbook-search" : "vsslssmod:nutrition-handbook-search-pinyin"));
        // Restoring text fires the native change handler, which also filters the grid.
        if (search.Length > 0) SingleComposer.GetTextInput("nutrition-search").SetValue(search);
        else Filter();
    }

    private void Filter()
    {
        if (SingleComposer is null || grid is null) return;
        SingleComposer.GetToggleButton("nutrition-sort-content").SetValue(sortByContent);
        SingleComposer.GetToggleButton("nutrition-sort-name").SetValue(!sortByContent);
        SingleComposer.GetToggleButton("nutrition-edible").SetValue(edibleOnly);
        SingleComposer.GetVerticalTab("nutrition-categories").SetValue(Array.IndexOf(Categories, category), false);
        if (loading is not null)
        {
            SingleComposer.GetDynamicText("nutrition-count").SetNewText(Lang.Get("vsslssmod:nutrition-loading"));
            return;
        }
        var index = Nutrients.IndexOf(category);
        var pieSearch = search.Replace("派", "馅饼", StringComparison.Ordinal);
        // ZeroPinyin uses a 64-bit query mask with one bit reserved for acceptance.
        var phonetic = pinyin is not null && search.Length is > 0 and < 64 ? search.ToLowerInvariant() : "";
        var matches = entries.Where(entry =>
            (!edibleOnly || entry.Edible)
            && (category == "all" || category == "water" && entry.Dose.WaterL > 0
                || index >= 0 && entry.Dose.Known[index] && entry.Dose.Nutrients[index] > 0)
            && (search.Length == 0 || entry.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || pieSearch != search && entry.Stack.Block is BlockPie && entry.Name.Contains(pieSearch, StringComparison.CurrentCultureIgnoreCase)
                || entry.Code.Contains(search, StringComparison.OrdinalIgnoreCase)
                || phonetic.Length > 0 && MatchesPinyin(entry.Name, phonetic)));
        var displayed = (sortByContent
            ? matches.OrderByDescending(entry => category == "water" ? entry.Dose.WaterL
                : index >= 0 ? entry.Dose.Nutrients[index] : entry.Dose.EnergyKJ)
            : matches).ToArray();
        SingleComposer.GetDynamicText("nutrition-count").SetNewText(Lang.Get("vsslssmod:nutrition-count", displayed.Length));
        grid.SetEntries(displayed, category, SingleComposer.GetScrollbar("nutrition-scroll"));
    }

    private bool MatchesPinyin(string name, string query)
    {
        try { return pinyin?.Invoke(name, query) == true; }
        catch (Exception ex)
        {
            pinyin = null;
            api.Logger.Warning("[vsslssmod] Pinyin Search failed: {0}", ex.GetBaseException().Message);
            return false;
        }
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

    // Null/empty means excluded from the native handbook (including obsolete mod items).
    internal static IEnumerable<ItemStack> PreviewStacks(CollectibleObject collectible, ICoreClientAPI api)
    {
        foreach (var stack in collectible.GetHandBookStacks(api) ?? []) yield return stack.Clone();
    }

    internal static bool IsEdible(ItemStack stack, IWorldAccessor world, EntityPlayer player)
    {
        if (stack.Block is BlockMeal meal)
        {
            var servings = FoodCatalog.MealServings(meal, world, stack);
            return float.IsFinite(servings) && servings > 0 && meal.GetNonEmptyContents(world, stack).Length > 0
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
    {
        if (stack.Block is BlockMeal meal)
        {
            var servings = FoodCatalog.MealServings(meal, world, stack);
            var contents = meal.GetNonEmptyContents(world, stack);
            var dose = new FoodDose();
            if (float.IsFinite(servings) && servings > 0 && contents.Length > 0)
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
            foreach (var dough in ingredients.First(i => i.Code == "dough").ValidStacks)
            {
                var bottom = dough.ResolvedItemstack!.Clone();
                bottom.StackSize = dough.StackSize;
                var portion = filling.Clone();
                portion.StackSize = fillingOption.StackSize;
                var pie = new ItemStack(block);
                ItemStack[] contents = [bottom, portion, portion, portion, portion, null!];
                block.SetContents(pie, contents);
                pie.Attributes.SetInt("pieSize", 1);
                pie.Attributes.SetFloat("quantityServings", .25f);
                pie.Attributes.SetInt("bakeLevel", 2);
                pie.TempAttributes.SetString("nutritionRecipePage", "handbook-mealrecipe-" + recipe.Code + "-pie");
                yield return pie;

                var top = ingredients.First(i => i.Code == "crust").ValidStacks
                    .FirstOrDefault(option => option.ResolvedItemstack?.Collectible == bottom.Collectible);
                if (top is null) continue;
                var covered = pie.Clone();
                covered.TempAttributes.SetString("nutritionRecipePage", pie.TempAttributes.GetString("nutritionRecipePage"));
                contents[5] = bottom.Clone();
                contents[5].StackSize = top.StackSize;
                block.SetContents(covered, contents);
                yield return covered;
            }
            yield break; // A filling can appear on several equivalent native recipe pages.
        }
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
        {
            var first = grid?.FirstIndex ?? 0;
            ClearComposers();
            Compose();
            if (first > 0) grid?.RevealRow(first, SingleComposer.GetScrollbar("nutrition-scroll"));
        }
        ContinueLoading();
        base.OnRenderGUI(deltaTime);
    }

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
