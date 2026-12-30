using HarmonyLib;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.World;

/// <summary>Preserves native interactions and item-count semantics for water and latrine slurry.</summary>
internal sealed partial class NativeWaterTransfer : IDisposable
{
    private const string PatchId = "vsslssmod.water";
    private static readonly Dictionary<BlockLiquidContainerBase, ICoreAPI> Apis = new();
    private static Harmony? harmony;
    private static int owners;
    private readonly ICoreAPI api;
    [ThreadStatic] private static WaterBatch? fillingSource;
    [ThreadStatic] private static WellFillContext? fillingWell;
    [ThreadStatic] private static bool routingBarrel;

    private sealed record WellFillContext(Server.ServerCoordinator Owner, BlockPos Position);

    public NativeWaterTransfer(ICoreAPI api)
    {
        this.api = api;
        if (owners++ > 0) return;
        harmony = new(PatchId);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.GetMergableQuantity),
                [typeof(ItemStack), typeof(ItemStack), typeof(EnumMergePriority)]),
            postfix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(WaterStackMergableQuantity)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.TryMergeStacks),
                [typeof(ItemStackMergeOperation)]),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(WaterStackMerge)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemSlotWatertight), "ActivateSlotLeftClick"),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(PourIntoCookingSlot)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemSlotWatertight), "ActivateSlotRightClick"),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(DrawFromCookingSlot)));
        var type = typeof(BlockLiquidContainerBase);
        harmony.Patch(AccessTools.DeclaredMethod(type, nameof(BlockLiquidContainerBase.OnHeldInteractStart)),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(BathtubInteract)));
        harmony.Patch(AccessTools.Method(type, nameof(BlockLiquidContainerBase.TryPutLiquid),
            [typeof(ItemStack), typeof(ItemStack), typeof(float)]),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(PutHeld)));
        harmony.Patch(AccessTools.Method(type, nameof(BlockLiquidContainerBase.TryPutLiquid),
            [typeof(BlockPos), typeof(ItemStack), typeof(float)]),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(PutPlaced)));
        harmony.Patch(AccessTools.Method(type, nameof(BlockLiquidContainerBase.TryFillFromBlock),
            [typeof(ItemSlot), typeof(EntityAgent), typeof(BlockPos)]),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(BeginFill)),
            finalizer: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(EndFill)));
        harmony.Patch(AccessTools.DeclaredMethod(type, nameof(BlockLiquidContainerBase.TryFillFromBlock),
            [typeof(EntityItem), typeof(BlockPos)]),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(FillDropped)));
        harmony.Patch(AccessTools.Method(type, nameof(BlockLiquidContainerBase.GetNutritionPropertiesPerLitre)),
            postfix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(DrinkableWater)));
        harmony.Patch(AccessTools.DeclaredMethod(type, "tryEatStop"),
            prefix: new HarmonyMethod(typeof(NativeWaterTransfer), nameof(NativeDrinkStop)));
    }

    private static void WaterStackMergableQuantity(ItemStack sinkStack, ItemStack sourceStack,
        EnumMergePriority priority, ref int __result)
    {
        if (!WaterQuality.IsWater(sinkStack) || !WaterQuality.IsWater(sourceStack)) return;
        try
        {
            if (WaterMetadata.HasTag(sinkStack)) _ = WaterMetadata.Read(sinkStack, 0);
            if (WaterMetadata.HasTag(sourceStack)) _ = WaterMetadata.Read(sourceStack, 0);
        }
        catch (InvalidDataException) { __result = 0; return; }
        if (!WaterTransfer.Matches(sinkStack, sourceStack, allowBrine: false)) { __result = 0; return; }
        __result = Math.Max(__result, Math.Max(0,
            Math.Min(sinkStack.Collectible.MaxStackSize - sinkStack.StackSize, sourceStack.StackSize)));
    }

    public void RegisterBlocks()
    {
        foreach (var block in api.World.Blocks.OfType<BlockLiquidContainerBase>()) Apis[block] = api;
    }

    public void Dispose()
    {
        foreach (var block in Apis.Where(pair => ReferenceEquals(pair.Value, api)).Select(pair => pair.Key).ToArray())
            Apis.Remove(block);
        if (--owners == 0) { harmony?.UnpatchAll(PatchId); harmony = null; }
    }

    private static bool Enabled(BlockLiquidContainerBase block, out ICoreAPI api)
    {
        if (!Apis.TryGetValue(block, out api!)) return false;
        return api.Side == EnumAppSide.Server
            && api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig.Mode == "survival";
    }

    private static bool BathtubInteract(BlockLiquidContainerBase __instance, EntityAgent byEntity,
        ItemSlot itemslot, BlockSelection? blockSel, bool firstEvent, ref EnumHandHandling handHandling)
    {
        // The placed container may ask the held item to handle the same interaction.
        // Let its own transfer path continue without starting another held action.
        if (routingBarrel) return false;
        // Native liquid containers consume the held interaction before an ordinary
        // block receives it. Route our reservoirs; Shift retains native placement.
        if (!__instance.AllowHeldLiquidTransfer || byEntity.Controls.ShiftKey || blockSel is null
            || byEntity is not EntityPlayer { Player: { } player }) return true;
        var target = byEntity.World.BlockAccessor.GetBlock(blockSel.Position);
        if (target is BlockBarrel barrel && itemslot.Itemstack is { } held
            && Apis.TryGetValue(__instance, out var api)
            && (api.Side == EnumAppSide.Client || Enabled(__instance, out _))
            && byEntity.World.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityBarrel { Sealed: false }
            && WaterQuality.IsWater(__instance.GetContent(held)) && WaterQuality.IsWater(barrel.GetContent(blockSel.Position)))
        {
            handHandling = EnumHandHandling.PreventDefault;
            // The native placed-barrel interaction transfers the actual amount and
            // checks claims. Do not predict inventory changes on the client.
            if (api.Side == EnumAppSide.Server)
            {
                routingBarrel = true;
                try { barrel.OnBlockInteractStart(byEntity.World, player, blockSel); }
                finally { routingBarrel = false; }
            }
            return false;
        }
        if (target is not BlockBathtub) return true;
        handHandling = EnumHandHandling.PreventDefault;
        // The server's start packet uses firstEvent=false; step callbacks do not enter here.
        if (firstEvent || byEntity.World.Side == EnumAppSide.Server)
            target.OnBlockInteractStart(byEntity.World, player, blockSel);
        return false;
    }

    private static void DrinkableWater(BlockLiquidContainerBase __instance, ItemStack itemstack,
        ref FoodNutritionProperties? __result)
    {
        // Vanilla plain water has no nutrition descriptor, so its existing drinking animation needs
        // a zero-nutrition descriptor. This adds no satiety, nutrition, healing or alcohol.
        if (__result is null && __instance.CanDrinkFrom && WaterQuality.IsWater(__instance.GetContent(itemstack))
            && Apis.TryGetValue(__instance, out var api)
            && (api.Side == EnumAppSide.Client || Enabled(__instance, out _)))
            __result = new() { Satiety = 0, FoodCategory = EnumFoodCategory.Unknown };
    }

    private static bool NativeDrinkStop(BlockLiquidContainerBase __instance, float secondsUsed, ItemSlot slot, EntityAgent byEntity)
    {
        if (slot.Itemstack is null || !Apis.TryGetValue(__instance, out var api)
            || !WaterQuality.IsWater(__instance.GetContent(slot.Itemstack))) return true;
        if (api.Side == EnumAppSide.Client) return true;
        if (!Enabled(__instance, out _)) return true;
        if (secondsUsed >= 0.95f && byEntity is EntityPlayer { Player: IServerPlayer player })
            api.ModLoader.GetModSystem<SeraphModSystem>().DrinkFromContainer(player, slot, __instance);
        return false;
    }

    // Vintage Story 1.22.7 names this native parameter `itemslot`. Harmony binds
    // auxiliary parameters by name, so keeping the exact API name is required.
    private static bool BeginFill(BlockLiquidContainerBase __instance, ItemSlot itemslot, EntityAgent byEntity,
        BlockPos pos, out WaterBatch? __state, ref bool __result)
    {
        __state = fillingSource;
        if (Enabled(__instance, out var api)
            && api.ModLoader.GetModSystem<SeraphModSystem>().Server is { } owner
            && IsWellTarget(api.World, pos)
            && TryFillFromVirtualWell(__instance, itemslot, byEntity, pos, owner))
        {
            __result = true;
            return false;
        }
        fillingSource = Enabled(__instance, out api)
            ? WaterQuality.WorldSource(api.World, pos, api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig) : null;
        return true;
    }

    private static Exception? EndFill(Exception? __exception, WaterBatch? __state)
    {
        fillingSource = __state;
        return __exception;
    }

    // OnGroundIdle uses a separate overload. Its native equality check rejects a
    // partly filled vessel as soon as the stored water has quality metadata.
    private static bool FillDropped(BlockLiquidContainerBase __instance, EntityItem byEntityItem, BlockPos pos)
    {
        if (!Enabled(__instance, out var api) || byEntityItem.Itemstack is not { } vessel
            || !WaterInteractionTarget.TryGetWaterAt(api.World.BlockAccessor, pos, out var fluid, out _)) return true;
        var props = fluid.Attributes?["waterTightContainerProps"].AsObject<WaterTightContainableProps>();
        if (props is not { Containable: true, WhenFilled.Stack: { } fill }) return true;
        if (fill.ResolvedItemstack is null && !fill.Resolve(api.World, "dropped water container")) return false;
        if (fill.ResolvedItemstack is not { } source || !WaterQuality.IsWater(source)) return true;
        if (__instance.GetCurrentLitres(vessel) >= __instance.CapacityLitres) return false;
        var batch = WaterQuality.WorldSource(api.World, pos, api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig);
        if (batch is null) return false;
        var incoming = source.Clone();
        incoming.StackSize = (int)Math.Ceiling(WaterTransfer.Units(incoming) * __instance.CapacityLitres);
        WaterMetadata.WriteAt(api.World, incoming, batch);
        var moved = __instance.SplitStackAndPerformAction(byEntityItem, byEntityItem.Slot,
            stack => __instance.TryPutLiquid(stack, incoming, __instance.CapacityLitres));
        if (moved > 0)
        {
            byEntityItem.WatchedAttributes.MarkPathDirty("itemstack");
            api.World.PlaySoundAt(props.FillSound, pos, -.4);
        }
        return false;
    }

    private static bool PutHeld(BlockLiquidContainerBase __instance, ItemStack containerStack,
        ItemStack liquidStack, float desiredLitres, ref int __result)
    {
        if (!Apis.TryGetValue(__instance, out var api)
            || api.Side != EnumAppSide.Client && !Enabled(__instance, out _)
            || !WaterQuality.IsWater(liquidStack) && !LatrineWasteStorage.IsSlurry(liquidStack)) return true;
        __result = 0;
        var content = __instance.GetContent(containerStack);
        var capacity = (containerStack.Collectible as ILiquidSink)?.CapacityLitres ?? 0;
        var replacement = LatrineWasteStorage.IsSlurry(liquidStack)
            ? SlurryMixture(api.World, content, liquidStack, desiredLitres, capacity, out var moved)
            : Mixture(api, content, liquidStack, desiredLitres, capacity, 15, out moved);
        if (replacement is not null)
        {
            if (WaterQuality.IsWater(liquidStack) && fillingWell is { } well && !well.Owner.TryExtractWell(well.Position, moved / (double)
                BlockLiquidContainerBase.GetContainableProps(liquidStack)!.ItemsPerLitre)) return false;
            __instance.SetContent(containerStack, replacement);
            __result = moved;
        }
        return false;
    }

    private static bool TryFillFromVirtualWell(BlockLiquidContainerBase container, ItemSlot slot,
        EntityAgent byEntity, BlockPos pos, Server.ServerCoordinator owner)
    {
        if (slot.Itemstack is null || slot.StackSize != 1) return false;
        var sink = slot.Itemstack.Collectible as ILiquidSink;
        var capacity = sink?.CapacityLitres ?? container.CapacityLitres;
        if (!float.IsFinite(capacity) || capacity <= 0) return false;
        if (!owner.TryGetWellSupply(pos, capacity, out var batch, out var drawL)) return false;
        var api = Apis[container];
        var item = api.World.GetItem(new AssetLocation("game:waterportion"));
        if (item is null) return false;
        var props = BlockLiquidContainerBase.GetContainableProps(new ItemStack(item));
        if (props is not { Containable: true, ItemsPerLitre: > 0 }) return false;
        var count = (int)Math.Ceiling(drawL * props.ItemsPerLitre);
        if (count <= 0) return false;
        var source = new ItemStack(item, count);
        var previous = fillingSource;
        var previousWell = fillingWell;
        var moved = 0;
        try
        {
            fillingSource = batch;
            fillingWell = new(owner, pos.Copy());
            moved = container.TryPutLiquid(slot.Itemstack, source, (float)drawL);
        }
        finally
        {
            fillingSource = previous;
            fillingWell = previousWell;
        }
        if (moved <= 0) return false;
        if (byEntity is EntityPlayer { Player: IServerPlayer player }) owner.SendWellFillReveal(player, pos);
        return true;
    }

    private static bool IsWellTarget(IWorldAccessor world, BlockPos pos)
    {
        for (var dx = -1; dx <= 1; dx++)
            for (var dz = -1; dz <= 1; dz++)
            {
                var block = world.BlockAccessor.GetBlock(pos.AddCopy(dx, 0, dz));
                if (block.Code?.Domain == "vsslssmod"
                    && block.Code.Path is "wellhead" or "wellwall") return true;
            }
        return false;
    }

    private static bool PutPlaced(BlockLiquidContainerBase __instance, BlockPos pos,
        ItemStack liquidStack, float desiredLitres, ref int __result)
    {
        if (!Apis.TryGetValue(__instance, out var api)
            || api.Side != EnumAppSide.Client && !Enabled(__instance, out _)
            || !WaterQuality.IsWater(liquidStack) && !LatrineWasteStorage.IsSlurry(liquidStack)) return true;
        __result = 0;
        if (api.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityContainer) return false;
        var replacement = LatrineWasteStorage.IsSlurry(liquidStack)
            ? SlurryMixture(api.World, __instance.GetContent(pos), liquidStack, desiredLitres, __instance.CapacityLitres, out var moved)
            : Mixture(api, __instance.GetContent(pos), liquidStack, desiredLitres,
                __instance.CapacityLitres, WaterQuality.Ambient(api.World, pos), out moved);
        if (replacement is not null) { SetPlacedContent(api.World, __instance, pos, replacement); __result = moved; }
        return false;
    }

    private static ItemStack? Mixture(ICoreAPI api, ItemStack? current, ItemStack source,
        float desiredL, float capacityL, double ambient, out int moved)
    {
        moved = 0;
        var units = WaterTransfer.Units(source);
        if (units <= 0 || !float.IsFinite(desiredL) || desiredL <= 0 || !float.IsFinite(capacityL)
            || capacityL <= 0 || capacityL > 10000 || capacityL * units > int.MaxValue) return null;
        var requested = (int)Math.Floor(Math.Min(desiredL, capacityL) * units + 1e-5);
        var capacity = (int)Math.Floor(capacityL * units + 1e-5);
        return WaterTransfer.Pour(api.World, api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig,
            current, source, requested, capacity, ambient, out moved, fillingSource);
    }

    internal static void SetPlacedContent(IWorldAccessor world, BlockLiquidContainerBase container, BlockPos pos, ItemStack? content)
    {
        // Native SetContent(BlockPos, ...) performs a slot transfer, not replacement.
        var entity = world.BlockAccessor.GetBlockEntity(pos) as BlockEntityContainer
            ?? throw new InvalidOperationException("Liquid container entity missing.");
        var slot = entity.Inventory[container.GetContainerSlotId(pos)];
        slot.Itemstack = content; slot.MarkDirty(); entity.MarkDirty(true);
    }
}
