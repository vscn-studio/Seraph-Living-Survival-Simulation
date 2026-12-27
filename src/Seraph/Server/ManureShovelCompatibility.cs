using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using ProtoBuf;
using Seraph.World;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

[ProtoContract]
internal sealed class ManureShovelCtrlPacket
{
    [ProtoMember(1)] public int X { get; set; }
    [ProtoMember(2)] public int Y { get; set; }
    [ProtoMember(3)] public int Z { get; set; }
    [ProtoMember(4)] public int Dimension { get; set; }
}

internal sealed class ManureShovelCompatibility : IDisposable
{
    private const string ChannelName = "vsslssmod.manure-shovel";
    private const string LoadKey = "vsslssmod:shovel-manure-v1";
    private const string ActionKey = "vsslssmod:shovel-manure-action";
    private const string DropKey = "vsslssmod:shovel-manure-drop";
    private const string HarmonyId = "vsslssmod.manure-shovel";
    private static readonly HashSet<ManureShovelCompatibility> Owners = [];
    private static readonly Harmony Harmony = new(HarmonyId);
    private static readonly ConditionalWeakTable<EntityPlayer, CtrlIntent> CtrlIntents = new();

    private sealed record CtrlIntent(ItemStack Stack, BlockPos Position, long Expires);

    internal ManureShovelCompatibility(ICoreAPI api)
    {
        if (Owners.Count == 0)
        {
            try
            {
                Patch(nameof(CollectibleObject.OnHeldUseStart), nameof(Start));
                Patch(nameof(CollectibleObject.OnHeldUseStep), nameof(Step));
                Patch(nameof(CollectibleObject.OnHeldUseStop), nameof(End));
                Patch(nameof(CollectibleObject.OnHeldUseCancel), nameof(End));
                Harmony.Patch(AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldItemInfo)),
                    postfix: new HarmonyMethod(typeof(ManureShovelCompatibility), nameof(Info)));
                Harmony.Patch(AccessTools.Method(typeof(EntityItem), nameof(EntityItem.CanCollect)),
                    prefix: new HarmonyMethod(typeof(ManureShovelCompatibility), nameof(CanCollect)));
            }
            catch (Exception error)
            {
                Harmony.UnpatchAll(HarmonyId);
                api.Logger.Warning("[vsslssmod] Manure shovel integration unavailable: {0}", error.GetBaseException().Message);
                return;
            }
        }

        if (api is ICoreClientAPI client)
            client.Network.RegisterChannel(ChannelName).RegisterMessageType<ManureShovelCtrlPacket>();
        if (api is ICoreServerAPI server)
            server.Network.RegisterChannel(ChannelName).RegisterMessageType<ManureShovelCtrlPacket>()
                .SetMessageHandler<ManureShovelCtrlPacket>(ReceivePhysicalCtrl);

        Owners.Add(this);
        api.Logger.Notification("[vsslssmod] Ctrl + left-click scoops manure onto a shovel; left-click unloads it.");
    }

    private static void Patch(string target, string prefix) => Harmony.Patch(
        AccessTools.Method(typeof(CollectibleObject), target), prefix: new HarmonyMethod(typeof(ManureShovelCompatibility), prefix));

    private static bool Start(ItemSlot slot, EntityAgent byEntity, BlockSelection? blockSel,
        EnumHandInteract useType, bool firstEvent, ref EnumHandHandling handling)
    {
        if (useType != EnumHandInteract.HeldItemAttack || slot.Itemstack?.Collectible.Tool != EnumTool.Shovel
            || byEntity is not EntityPlayer entityPlayer || entityPlayer.Player is not { } player) return true;

        bool physicalCtrl = byEntity.Api is ICoreClientAPI client && PhysicalCtrlDown(client);
        bool signaledCtrl = false;
        if (firstEvent && byEntity.World.Side == EnumAppSide.Server && CtrlIntents.TryGetValue(entityPlayer, out var intent))
        {
            CtrlIntents.Remove(entityPlayer);
            signaledCtrl = ReferenceEquals(intent.Stack, slot.Itemstack)
                && blockSel?.Position.Equals(intent.Position) == true
                && byEntity.World.ElapsedMilliseconds <= intent.Expires;
        }

        bool loaded = slot.Itemstack.Attributes.HasAttribute(LoadKey);
        bool scoop = (byEntity.Controls.CtrlKey || physicalCtrl || signaledCtrl) && blockSel != null
            && IsManureSource(byEntity.World, blockSel.Position, byEntity.World.BlockAccessor.GetBlock(blockSel.Position));
        bool continuing = byEntity.Attributes.GetBool(ActionKey);
        if (!loaded && !scoop && !continuing) return true;

        handling = EnumHandHandling.PreventDefault;
        byEntity.Attributes.SetBool(ActionKey, true);
        if (firstEvent && !continuing && !loaded && scoop && physicalCtrl && byEntity.Api is ICoreClientAPI clientApi)
            clientApi.Network.GetChannel(ChannelName).SendPacket(new ManureShovelCtrlPacket
            {
                X = blockSel!.Position.X,
                Y = blockSel.Position.Y,
                Z = blockSel.Position.Z,
                Dimension = blockSel.Position.dimension
            });

        if (!firstEvent || continuing || byEntity.World.Side != EnumAppSide.Server) return false;
        if (loaded) Unload(slot, player, blockSel);
        else Scoop(slot, player, blockSel!);
        return false;
    }

    private static bool PhysicalCtrlDown(ICoreClientAPI api)
    {
        bool[] keys = api.Input.KeyboardKeyStateRaw;
        return keys[(int)GlKeys.ControlLeft] || keys[(int)GlKeys.ControlRight];
    }

    private static void ReceivePhysicalCtrl(IServerPlayer player, ManureShovelCtrlPacket packet)
    {
        if (Owners.Count == 0 || packet is null) return;
        EntityPlayer entity = player.Entity;
        ItemStack? stack = player.InventoryManager.ActiveHotbarSlot.Itemstack;
        if (stack?.Collectible.Tool != EnumTool.Shovel) return;
        CtrlIntents.Remove(entity);
        CtrlIntents.Add(entity, new CtrlIntent(stack,
            new BlockPos(packet.X, packet.Y, packet.Z, packet.Dimension), entity.World.ElapsedMilliseconds + 2000));
    }

    private static bool Step(EntityAgent byEntity, ref EnumHandInteract __result)
    {
        if (!byEntity.Attributes.GetBool(ActionKey)) return true;
        __result = EnumHandInteract.HeldItemAttack;
        return false;
    }

    private static bool End(EntityAgent byEntity)
    {
        bool handled = byEntity.Attributes.GetBool(ActionKey);
        byEntity.Attributes.RemoveAttribute(ActionKey);
        return !handled;
    }

    internal static bool IsSource(Block block) => block.Code is { } code &&
        (code.Domain == "vsslssmod" && (Family(code.Path, "smallpoop") || Family(code.Path, "compostdung"))
        || code.Domain == "naturalfertilizer" && (code.Path is "manurestack" or "manureheap"
            || Family(code.Path, "dung") || Family(code.Path, "smallpoop") || Family(code.Path, "chickenpoop"))
        || code.Domain == "bodyphys" && code.Path == "manureheap");

    private static bool IsManureSource(IWorldAccessor world, BlockPos position, Block block)
        => IsSource(block) || block.Code is { Domain: "game", Path: "groundstorage" }
            && world.BlockAccessor.GetBlockEntity(position) is IBlockEntityContainer container
            && container.Inventory.Any(slot => IsManure(slot.Itemstack));

    private static bool Family(string path, string family) => path == family || path.StartsWith(family + "-", StringComparison.Ordinal);

    private static bool IsManure(ItemStack? stack) => stack?.Collectible.Code.ToString() is
        "vsslssmod:manure" or "naturalfertilizer:manure";

    private static void Scoop(ItemSlot shovel, IPlayer player, BlockSelection selection)
    {
        IWorldAccessor world = player.Entity.World;
        if (!world.Claims.TryAccess(player, selection.Position, EnumBlockAccessFlags.BuildOrBreak)) return;
        if (player.Entity.Api.ModLoader.GetModSystem<ModSystemBlockReinforcement>()?.IsReinforced(selection.Position) == true) return;

        Block block = world.BlockAccessor.GetBlock(selection.Position);
        if (!IsManureSource(world, selection.Position, block)) return;
        BlockEntity? blockEntity = world.BlockAccessor.GetBlockEntity(selection.Position);
        ItemStack? manure;
        if (block.Code.Path is "manureheap" or "manurestack" or "groundstorage")
        {
            IInventory? inventory = (blockEntity as IBlockEntityContainer)?.Inventory;
            ItemSlot? source = inventory?.FirstOrDefault(candidate => !candidate.Empty && IsManure(candidate.Itemstack));
            if (source?.Itemstack is null) return;
            manure = source.TakeOut(Math.Min(4, source.StackSize));
            Store(shovel, manure);
            source.MarkDirty();
            if (inventory!.All(candidate => candidate.Empty)) world.BlockAccessor.SetBlock(0, selection.Position);
            else blockEntity!.MarkDirty(true);
        }
        else
        {
            ItemStack[] drops = block.GetDrops(world, selection.Position, player)
                .Where(stack => stack is { StackSize: > 0 }).ToArray();
            if (drops.Length != 1 || !IsManure(drops[0])) return;
            manure = drops[0].Clone();
            world.BlockAccessor.SetBlock(0, selection.Position);
            Store(shovel, manure);
        }

        world.BlockAccessor.MarkBlockDirty(selection.Position);
        shovel.MarkDirty();
    }

    private static void Store(ItemSlot shovel, ItemStack manure)
    {
        var tree = new TreeAttribute();
        tree.SetString("code", manure.Collectible.Code.ToString());
        tree.SetInt("quantity", manure.StackSize);
        tree["attributes"] = manure.Attributes.Clone();
        shovel.Itemstack!.Attributes[LoadKey] = tree;
    }

    private static void Unload(ItemSlot shovel, IPlayer player, BlockSelection? selection)
    {
        IWorldAccessor world = player.Entity.World;
        ITreeAttribute? load = shovel.Itemstack!.Attributes.GetTreeAttribute(LoadKey);
        string? code = load?.GetString("code");
        int quantity = load?.GetInt("quantity") ?? 0;
        if (code is not ("vsslssmod:manure" or "naturalfertilizer:manure") || quantity <= 0) return;
        Item? item = world.GetItem(new AssetLocation(code));
        if (item is null) return;
        if (selection is not null && !world.Claims.TryAccess(player, selection.Position, EnumBlockAccessFlags.Use)) return;
        if (selection is not null && player.Entity.Api.ModLoader.GetModSystem<ModSystemBlockReinforcement>()
                ?.IsLockedForInteract(selection.Position, player) == true) return;

        var remainder = new DummySlot(new ItemStack(item, quantity)
        {
            Attributes = load!.GetTreeAttribute("attributes")?.Clone() ?? new TreeAttribute()
        });
        BlockEntity? target = selection is null ? null : world.BlockAccessor.GetBlockEntity(selection.Position);
        if (target is BlockEntityBarrel { Sealed: true }) return;
        bool fermenting = selection is not null && world.BlockAccessor.GetBlock(selection.Position).Code
            is { Domain: "naturalfertilizer", Path: "manurepile" };

        if (!fermenting && target is IBlockEntityContainer container)
        {
            int capacity = target is BlockEntityItemPile pile ? pile.MaxStackSize
                : target is BlockEntityGroundStorage ? Math.Min(12, item.MaxStackSize)
                : int.MaxValue;
            if (target.GetType().FullName == "naturalfertilizer.BlockEntityManureStack")
                capacity = (int?)AccessTools.Property(target.GetType(), "Capacity")?.GetValue(target) ?? 32;
            int room = Math.Max(0, capacity - container.Inventory.Sum(slot => slot.StackSize));
            foreach (ItemSlot sink in container.Inventory)
            {
                if (remainder.Empty || room <= 0) break;
                int transfer = Math.Min(room, Math.Min(remainder.StackSize, Math.Max(0, item.MaxStackSize - sink.StackSize)));
                if (transfer <= 0) continue;
                room -= remainder.TryPutInto(world, sink, transfer);
                load.SetInt("quantity", remainder.StackSize);
            }
            target.MarkDirty(true);
        }

        if (!remainder.Empty)
        {
            Vec3d position = selection is null
                ? player.Entity.Pos.XYZ.Add(0, .5, 0)
                : selection.Position.ToVec3d().Add(.5, .5, .5)
                    .Add(selection.Face.Normalf.X * .7, selection.Face.Normalf.Y * .7, selection.Face.Normalf.Z * .7);
            while (!remainder.Empty)
            {
                int count = Math.Min(item.MaxStackSize, remainder.StackSize);
                ItemStack droppedStack = remainder.Itemstack!.Clone();
                droppedStack.StackSize = count;
                EntityItem? dropped;
                try { dropped = world.SpawnItemEntity(droppedStack, position) as EntityItem; }
                catch (Exception error)
                {
                    load.SetInt("quantity", remainder.StackSize);
                    shovel.MarkDirty();
                    world.Logger.Warning("[vsslssmod] Could not unload manure from shovel: {0}", error.GetBaseException().Message);
                    return;
                }
                if (dropped is null)
                {
                    load.SetInt("quantity", remainder.StackSize);
                    shovel.MarkDirty();
                    return;
                }
                dropped.WatchedAttributes.SetBool(DropKey, true);
                remainder.TakeOut(count);
                load.SetInt("quantity", remainder.StackSize);
            }
        }

        shovel.Itemstack.Attributes.RemoveAttribute(LoadKey);
        shovel.MarkDirty();
    }

    private static bool CanCollect(EntityItem __instance, Entity byEntity, ref bool __result)
    {
        if (!__instance.WatchedAttributes.GetBool(DropKey) || byEntity is not EntityPlayer player
            || player.Player?.InventoryManager.ActiveHotbarSlot.Itemstack?.Collectible.Tool != EnumTool.Shovel) return true;
        __result = false;
        return false;
    }

    private static void Info(ItemSlot inSlot, StringBuilder dsc)
    {
        if (inSlot.Itemstack?.Collectible.Tool != EnumTool.Shovel) return;
        var load = inSlot.Itemstack.Attributes.GetTreeAttribute(LoadKey);
        dsc.AppendLine(load is null
            ? Lang.Get("vsslssmod:shovel-manure-empty")
            : Lang.Get("vsslssmod:shovel-manure-loaded", load.GetInt("quantity")));
    }

    public void Dispose()
    {
        if (!Owners.Remove(this) || Owners.Count != 0) return;
        CtrlIntents.Clear();
        Harmony.UnpatchAll(HarmonyId);
    }
}
