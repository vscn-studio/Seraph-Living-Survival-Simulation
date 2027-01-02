using System.Globalization;
using Seraph.Core.Framework;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using Entry = Seraph.Client.NutritionHandbookDialog.Entry;

namespace Seraph.Client;

// The creative grid supplies the slot geometry, scissor rectangles and shared textures.
// Only the viewport and one partially visible row need slots, even for large catalogues.
internal sealed class NutritionItemGrid : GuiElementItemSlotGrid
{
    private readonly Action<ItemStack> openRecipe;
    private readonly HashSet<ItemStack> failed = new(ReferenceEqualityComparer.Instance);
    private readonly ItemSlot[] slots;
    private readonly double pitch;
    private readonly int visibleRows;
    private NutritionTooltip? tooltip;
    private string category = "all";
    private long showTooltipAfter;
    private int visibleCount;

    internal Entry[] Entries { get; private set; } = [];
    internal int FirstIndex { get; private set; }
    private int ExtraRows => Math.Max(0, (Entries.Length + cols - 1) / cols - visibleRows);

    internal NutritionItemGrid(ICoreClientAPI api, int columns, int visibleRows, Action<ItemStack> openRecipe)
        : base(api, new DummyInventory(api, columns * (visibleRows + 1)), null, columns, null,
            ElementStdBounds.SlotGrid(EnumDialogArea.None, unscaledSlotPadding, unscaledSlotPadding, columns, visibleRows + 1))
    {
        this.openRecipe = openRecipe;
        this.visibleRows = visibleRows;
        pitch = GuiElementPassiveItemSlot.unscaledSlotSize + unscaledSlotPadding;
        KeyboardControlEnabled = false;
        var previews = (DummyInventory)inventory;
        slots = previews.Slots;
        previews.OnAcquireTransitionSpeed += (_, _, _) => 0;
    }

    internal void SetEntries(Entry[] entries, string selected, GuiElementScrollbar bar)
    {
        Entries = entries;
        category = selected;
        FirstIndex = -1;
        bar.SetScrollbarPosition(0);
        var height = InsideClipBounds.fixedHeight;
        bar.SetHeights((float)scaled(height), (float)scaled(height + ExtraRows * pitch));
    }

    internal void RevealRow(int index, GuiElementScrollbar bar)
    {
        bar.CurrentYPosition = (float)scaled(Math.Min(index / cols, ExtraRows) * pitch);
        bar.TriggerChanged();
    }

    internal void ScrollTo(float pixels)
    {
        // The native handle converts through float twice. Snap subpixel noise at row boundaries.
        var offset = Math.Clamp(Math.Round(pixels / (double)RuntimeEnv.GUIScale, 2), 0, ExtraRows * pitch);
        var row = (int)(offset / pitch);
        if (FirstIndex != row * cols)
        {
            FirstIndex = row * cols;
            visibleCount = Math.Min(slots.Length, Entries.Length - FirstIndex);
            for (var i = 0; i < slots.Length; i++)
                slots[i].Itemstack = i < visibleCount ? Entries[FirstIndex + i].Stack : null;
        }
        Bounds.fixedY = unscaledSlotPadding - (offset - row * pitch);
        Bounds.CalcWorldBounds();
        // Avoid queuing asynchronous native tooltip composition for each passing row.
        showTooltipAfter = api.ElapsedMilliseconds + 100;
    }

    // Native inventory input also moves stacks and pauses network updates on mouse up.
    // This grid only supports inspection and recipe navigation.
    public override bool Focusable => false;
    public override void OnMouseMove(ICoreClientAPI api, MouseEvent args) { }
    public override void OnMouseUp(ICoreClientAPI api, MouseEvent args) { }
    public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs args) { }

    private int SlotAt(int x, int y)
    {
        if (!IsPositionInside(x, y)) return -1;
        var column = (int)((x - Bounds.absX) / scaled(pitch));
        var row = (int)((y - Bounds.absY) / scaled(pitch));
        var index = row * cols + column;
        return index >= 0 && index < visibleCount && SlotBounds[index].PointInside(x, y) ? index : -1;
    }

    public override void OnMouseDownOnElement(ICoreClientAPI api, MouseEvent args)
    {
        if (args.Button != EnumMouseButton.Left) return;
        var index = SlotAt(args.X, args.Y);
        if (index < 0) return;
        args.Handled = true;
        openRecipe(slots[index].Itemstack!.Clone());
    }

    public override void RenderInteractiveElements(float deltaTime)
    {
        var x = api.Input.MouseX;
        var y = api.Input.MouseY;
        var hovered = SlotAt(x, y);
        var size = (float)scaled(GuiElementPassiveItemSlot.unscaledItemSize);
        for (var i = 0; i < visibleCount; i++)
        {
            var bounds = SlotBounds[i];
            if (bounds.absY >= InsideClipBounds.absY + InsideClipBounds.OuterHeight) break;
            if (bounds.absY + bounds.OuterHeight <= InsideClipBounds.absY) continue;
            api.Render.Render2DTexturePremultipliedAlpha(slotTexture.TextureId, bounds);
            if (i == hovered)
                api.Render.Render2DTexturePremultipliedAlpha(highlightSlotTexture.TextureId,
                    (int)(bounds.renderX - 2), (int)(bounds.renderY - 2), bounds.OuterWidthInt + 4, bounds.OuterHeightInt + 4);
            var slot = slots[i];
            if (slot.Itemstack is not { } stack || failed.Contains(stack)) continue;
            // A renderer from another mod can throw. Always restore the scissor for the next slot.
            api.Render.PushScissor(scissorBounds[i], stacking: true);
            try
            {
                api.Render.RenderItemstackToGui(slot, bounds.renderX + bounds.InnerWidth / 2,
                    bounds.renderY + bounds.InnerHeight / 2, 90, size, -1, deltaTime, showStackSize: false);
            }
            catch (Exception ex)
            {
                failed.Add(stack);
                api.Logger.Warning("[vsslssmod] Nutrition preview failed for {0}: {1}", stack.Collectible.Code, ex.Message);
            }
            finally { api.Render.PopScissor(); }
        }
        if (hovered < 0 || api.ElapsedMilliseconds < showTooltipAfter || failed.Contains(slots[hovered].Itemstack!)) return;
        tooltip ??= new NutritionTooltip(api);
        tooltip.Show(Entries[FirstIndex + hovered], category, slots[hovered], x, y, deltaTime);
    }

    public override void Dispose()
    {
        // Vanilla also calls Dispose while rebuilding the same grid's slot textures.
        tooltip?.Dispose();
        tooltip = null;
        failed.Clear();
        base.Dispose();
    }

    private sealed class NutritionTooltip(ICoreClientAPI api) : ItemstackComponentBase(api)
    {
        private Entry? entry;
        private string category = "all";

        internal void Show(Entry food, string selected, ItemSlot slot, int x, int y, float dt)
        {
            if (!ReferenceEquals(entry, food) || category != selected)
            {
                entry = food;
                category = selected;
                stackInfo.SetSourceSlot(null);
            }
            RenderItemstackTooltip(slot, x, y, dt);
        }

        protected override string OnRequireInfoText(ItemSlot slot) =>
            SelectionText(entry!, category) + "\n" + base.OnRequireInfoText(slot);
    }

    internal static string SelectionText(Entry food, string category)
    {
        static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        var index = Nutrients.IndexOf(category);
        var value = category == "water" ? Lang.Get("vsslssmod:food-water-only", Number(food.Dose.WaterL * 1000))
            : index >= 0 ? Lang.Get("vsslssmod:nutrition-category-" + category) + " "
                + Number(food.Dose.Nutrients[index]) + " " + Nutrients.All[index].Unit
            : Lang.Get("vsslssmod:food-energy-only", Number(food.Dose.EnergyKJ / 4.184));
        if (category != "all") value = "<strong><font color=\"#ff4040\">" + value + "</font></strong>";
        var detail = Lang.Get("vsslssmod:" + food.Basis) + " · " + value;
        return food.Stack.Block is BlockPie ? food.Name + "\n" + detail : detail;
    }
}
