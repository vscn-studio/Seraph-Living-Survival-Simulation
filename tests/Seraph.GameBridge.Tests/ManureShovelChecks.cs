using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

internal static class ManureShovelChecks
{
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic;
    private sealed class FecesBlock(Item manure) : Block
    {
        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer player, float multiplier = 1)
        {
            var feces = new ItemStack(manure, 3);
            feces.Attributes.SetDouble("vsslssmod:manureMassG", 75);
            feces.Attributes.SetString("vsslssmod:pathogens-v1", "{\"shigella\":0.5}");
            feces.Attributes.SetString("foreign:trace", "preserved");
            return [feces];
        }
    }

    private sealed class ManureContainer : BlockEntity, IBlockEntityContainer
    {
        public IInventory Inventory { get; }
        public string InventoryClassName => "manure-shovel-test";
        public void DropContents(Vec3d pos) { }
        public void CheckInventoryClearedMidTick() { }
        internal ManureContainer(ICoreAPI api, Item manure, int quantity)
        {
            Api = api;
            Pos = new BlockPos(7, 32, -4);
            Inventory = new InventoryGeneric(1, "manure-shovel-test", null) { Api = api };
            Inventory[0]!.Itemstack = new ItemStack(manure, quantity);
        }
    }

    internal static void Run(Assembly mod)
    {
        void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        Type bridge = mod.GetType("Seraph.Server.ManureShovelCompatibility", true)!;
        bool IsSource(string code) => (bool)bridge.GetMethod("IsSource", Hidden)!
            .Invoke(null, [new Block { Code = new AssetLocation(code), BlockId = 1 }])!;
        Require(IsSource("vsslssmod:smallpoop-1") && IsSource("vsslssmod:compostdung-4")
            && IsSource("naturalfertilizer:dung-wolf") && IsSource("naturalfertilizer:smallpoop-rat")
            && IsSource("naturalfertilizer:manurestack") && IsSource("bodyphys:manureheap"),
            "Supported Seraph, Natural Fertilizer and BodyPhys manure sources were not recognized.");
        Require(!IsSource("game:stone") && !IsSource("naturalfertilizer:compost") && !IsSource("bodyphys:body"),
            "Unrelated blocks were treated as manure sources.");

        var manure = new Item { Code = new("vsslssmod:manure"), ItemId = 100, MaxStackSize = 64 };
        var other = new Item { Code = new("game:flaxgrain"), ItemId = 101, MaxStackSize = 64 };
        var shovel = new Item { Code = new("game:shovel-iron"), ItemId = 102, Tool = EnumTool.Shovel };
        var held = new DummySlot(new ItemStack(shovel));
        var payload = new ItemStack(manure, 4);
        payload.Attributes.SetDouble("vsslssmod:manureMassG", 75);
        payload.Attributes.SetString("vsslssmod:pathogens-v1", "{\"shigella\":0.5}");
        payload.Attributes.SetString("foreign:trace", "preserved");
        bridge.GetMethod("Store", Hidden)!.Invoke(null, [held, payload]);
        ITreeAttribute load = held.Itemstack!.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1")
            ?? throw new Exception("Manure was not stored on the shovel.");
        Require(load.GetString("code") == "vsslssmod:manure" && load.GetInt("quantity") == 4,
            "Stored manure identity or quantity changed.");
        ITreeAttribute attributes = load.GetTreeAttribute("attributes")!;
        Require(attributes.GetDouble("vsslssmod:manureMassG") == 75
            && attributes.GetString("vsslssmod:pathogens-v1") == "{\"shigella\":0.5}"
            && attributes.GetString("foreign:trace") == "preserved",
            "Manure mass, pathogen or unrelated attributes were lost while loading the shovel.");

        bool IsManure(ItemStack stack) => (bool)bridge.GetMethod("IsManure", Hidden)!.Invoke(null, [stack])!;
        Require(IsManure(payload) && IsManure(new ItemStack(new Item { Code = new("naturalfertilizer:manure") }))
            && !IsManure(new ItemStack(other)), "A non-manure item can enter the shovel load.");

        bool removed = false;
        var air = new Block { BlockId = 0 };
        Block activeSource = new FecesBlock(manure) { Code = new("vsslssmod:smallpoop-1"), BlockId = 103 };
        BlockEntity? sourceEntity = null;
        var position = new BlockPos(7, 32, -4);
        var accessorType = typeof(IWorldAccessor).GetProperty("BlockAccessor")!.PropertyType;
        var accessor = RoutingProxy.Make(accessorType, (method, _) => method.Name switch
        {
            "GetBlock" => removed ? air : activeSource,
            "SetBlock" => SetBlock(),
            "GetBlockEntity" => sourceEntity,
            "MarkBlockDirty" or "MarkBlockEntityDirty" => null,
            _ => throw new Exception("Unexpected manure test block-access call " + method.Name)
        });
        var claimsType = typeof(IWorldAccessor).GetProperty("Claims")!.PropertyType;
        var claims = RoutingProxy.Make(claimsType, (method, _) => method.Name == "TryAccess" ? true
            : throw new Exception("Unexpected manure test claim call " + method.Name));
        EntityItem? spawned = null;
        bool failDropSpawn = false;
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (method, args) => method.Name switch
        {
            "get_BlockAccessor" => accessor,
            "get_Claims" => claims,
            "get_Side" => EnumAppSide.Server,
            "GetItem" => manure,
            "SetBlock" => SetBlock(),
            "SpawnItemEntity" => Spawn((ItemStack)args![0]!),
            _ => throw new Exception("Unexpected manure test world call " + method.Name)
        });
        object? SetBlock() { removed = true; return null; }
        EntityItem? Spawn(ItemStack stack)
        {
            if (failDropSpawn) return null;
            spawned = new EntityItem { Itemstack = stack.Clone() };
            return spawned;
        }
        var loader = (IModLoader)RoutingProxy.Make(typeof(IModLoader), (method, _) => method.Name == "GetModSystem" ? null
            : throw new Exception("Unexpected manure test mod-loader call " + method.Name));
        var worldApi = (Vintagestory.API.Common.ICoreAPI)RoutingProxy.Make(typeof(Vintagestory.API.Common.ICoreAPI),
            (method, _) => method.Name switch
            {
                "get_ModLoader" => loader,
                "get_World" => world,
                "get_Side" => EnumAppSide.Server,
                _ => null
            });
        var entity = new EntityPlayer { World = world, Api = worldApi };
        IPlayer playerForScoop = FixturePlayer.Make(entity, null!);
        var carriedShovel = new DummySlot(new ItemStack(shovel));
        var selection = new BlockSelection { Position = position, Face = BlockFacing.UP };
        bridge.GetMethod("Scoop", Hidden)!.Invoke(null, [carriedShovel, playerForScoop, selection]);
        ITreeAttribute scooped = carriedShovel.Itemstack!.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1")
            ?? throw new Exception("Server scoop did not load feces onto the shovel.");
        Require(removed && scooped.GetString("code") == "vsslssmod:manure" && scooped.GetInt("quantity") == 3,
            "Server scoop did not remove the manure source or retain the actual drop quantity.");
        bridge.GetMethod("Unload", Hidden)!.Invoke(null, [carriedShovel, playerForScoop, null]);
        Require(spawned?.Itemstack?.Collectible.Code.ToString() == "vsslssmod:manure"
            && spawned.Itemstack.StackSize == 3
            && spawned.Itemstack.Attributes.GetDouble("vsslssmod:manureMassG") == 75
            && spawned.Itemstack.Attributes.GetString("vsslssmod:pathogens-v1") == "{\"shigella\":0.5}"
            && spawned.Itemstack.Attributes.GetString("foreign:trace") == "preserved"
            && carriedShovel.Itemstack.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1") is null,
            "Unloading changed the saved manure quantity or its attributes.");

        var retryShovel = new DummySlot(new ItemStack(shovel));
        bridge.GetMethod("Store", Hidden)!.Invoke(null, [retryShovel, payload]);
        failDropSpawn = true;
        bridge.GetMethod("Unload", Hidden)!.Invoke(null, [retryShovel, playerForScoop, null]);
        Require(retryShovel.Itemstack!.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1")?.GetInt("quantity") == 4,
            "A failed item spawn consumed the shovel load.");
        failDropSpawn = false;
        bridge.GetMethod("Unload", Hidden)!.Invoke(null, [retryShovel, playerForScoop, null]);
        Require(retryShovel.Itemstack.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1") is null,
            "A previously failed unload could not be retried.");

        removed = false;
        activeSource = new Block { Code = new("game:groundstorage"), BlockId = 104 };
        var groundStorage = new ManureContainer(worldApi, manure, 6);
        sourceEntity = groundStorage;
        bridge.GetMethod("Scoop", Hidden)!.Invoke(null, [carriedShovel, playerForScoop, selection]);
        var partial = carriedShovel.Itemstack!.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1");
        Require(partial?.GetInt("quantity") == 4 && groundStorage.Inventory[0]!.StackSize == 2 && !removed,
            "Groundstored latrine manure did not scoop four portions while retaining the pile remainder.");
        carriedShovel.Itemstack.Attributes.RemoveAttribute("vsslssmod:shovel-manure-v1");
        var ordinaryGroundStorage = new ManureContainer(worldApi, other, 5);
        sourceEntity = ordinaryGroundStorage;
        bridge.GetMethod("Scoop", Hidden)!.Invoke(null, [carriedShovel, playerForScoop, selection]);
        Require(!removed && ordinaryGroundStorage.Inventory[0]!.StackSize == 5
            && carriedShovel.Itemstack.Attributes.GetTreeAttribute("vsslssmod:shovel-manure-v1") is null,
            "Ctrl-scooping ordinary ground storage removed non-manure contents.");

        Type packetType = bridge.Assembly.GetType("Seraph.Server.ManureShovelCtrlPacket", true)!;
        object packet = Activator.CreateInstance(packetType, true)!;
        packetType.GetProperty("X")!.SetValue(packet, 17);
        packetType.GetProperty("Y")!.SetValue(packet, 24);
        packetType.GetProperty("Z")!.SetValue(packet, -8);
        packetType.GetProperty("Dimension")!.SetValue(packet, 2);
        using var stream = new MemoryStream();
        ProtoBuf.Serializer.NonGeneric.Serialize(stream, packet);
        stream.Position = 0;
        object decoded = ProtoBuf.Serializer.NonGeneric.Deserialize(packetType, stream)!;
        Require((int)packetType.GetProperty("X")!.GetValue(decoded)! == 17
            && (int)packetType.GetProperty("Y")!.GetValue(decoded)! == 24
            && (int)packetType.GetProperty("Z")!.GetValue(decoded)! == -8
            && (int)packetType.GetProperty("Dimension")!.GetValue(decoded)! == 2,
            "Physical Ctrl intent did not preserve its target position and dimension.");

        var harmonyType = typeof(Harmony);
        Type apiType = typeof(Vintagestory.API.Common.ICoreAPI);
        var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (_, _) => null);
        var api = (Vintagestory.API.Common.ICoreAPI)RoutingProxy.Make(apiType,
            (method, _) => method.Name == "get_Logger" ? logger : null);
        IDisposable owner = (IDisposable)Activator.CreateInstance(bridge,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [api], null)!;
        try
        {
            var getPatched = harmonyType.GetMethod("GetAllPatchedMethods")!;
            var patched = (IEnumerable<MethodBase>)getPatched.Invoke(null, null)!;
            string[] expected = ["OnHeldUseStart", "OnHeldUseStep", "OnHeldUseStop", "OnHeldUseCancel", "GetHeldItemInfo", "CanCollect"];
            var getPatchInfo = harmonyType.GetMethod("GetPatchInfo")!;
            foreach (string name in expected)
            {
                bool found = patched.Any(method =>
                {
                    if (method.Name != name) return false;
                    object? patchInfo = getPatchInfo.Invoke(null, [method]);
                    if (patchInfo is null) return false;
                    var owners = (IEnumerable<string>)patchInfo.GetType().GetProperty("Owners")!.GetValue(patchInfo)!;
                    return owners.Contains("vsslssmod.manure-shovel");
                });
                if (!found)
                    throw new Exception($"Missing shovel hook {name}. Patched methods: {string.Join(", ", patched.Select(method => method.DeclaringType?.Name + "." + method.Name))}");
            }
        }
        finally { owner.Dispose(); }

        Console.WriteLine("PASS manure shovel: source filtering, server scoop/unload, actual quantity, pathogen/mass preservation, packet routing and hook lifecycle");
    }
}
