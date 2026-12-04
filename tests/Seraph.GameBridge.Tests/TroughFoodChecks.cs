using HarmonyLib;
using Seraph.Core.Framework;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

internal static class TroughFoodChecks
{
    internal static void Run(string gamePath)
    {
        using var bridge = new PathogenStackMerging();
        foreach (var size in new[] { "large", "small" }) CheckTrough(gamePath, size);
        Console.WriteLine("PASS native large/small trough feeding, interaction help, slot transfer, pathogen mixing and legacy stack loading");
    }

    private static void CheckTrough(string gamePath, string size)
    {
        const string key = PathogenMetadata.Key;
        var trough = new BlockEntityTrough();
        var selection = new BlockSelection { Position = new BlockPos(1, 2, 3, 0) };
        var hand = new DummySlot();
        var manager = (IPlayerInventoryManager)RoutingProxy.Make(typeof(IPlayerInventoryManager),
            (m, _) => m.Name == "get_ActiveHotbarSlot" ? hand : null);
        var player = FixturePlayer.Make(new EntityPlayer(), manager);
        var accessor = (IBlockAccessor)RoutingProxy.Make(typeof(IBlockAccessor), (m, _) => m.Name == "GetBlockEntity" ? trough : null);
        var cache = new Dictionary<string, object>();
        var items = new Dictionary<string, Item>();
        ICoreAPI api = null!;
        Item ItemFor(string path)
        {
            if (items.TryGetValue(path, out var item)) return item;
            item = new Item { Code = new(path), ItemId = items.Count + 1 };
            AccessTools.Field(typeof(CollectibleObject), "api").SetValue(item, api);
            return items[path] = item;
        }
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (m, args) => m.Name switch {
            "get_BlockAccessor" => accessor, "get_Side" => EnumAppSide.Server,
            "GetItem" => ItemFor(((AssetLocation)args![0]!).Path),
            "GetBlock" => new Block { Code = (AssetLocation)args![0]!, BlockId = 100 },
            "SearchItems" => new[] { ItemFor("pressedmash-redapple") },
            _ => null
        });
        api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_ObjectCache" => cache, "get_Side" => EnumAppSide.Server, _ => null
        });
        BlockTroughBase block = size == "large" ? new BlockTroughDoubleBlock() : new BlockTrough();
        block.Code = new("test:trough-" + size);
        block.Attributes = JsonObject.FromJson(File.ReadAllText(Path.Combine(gamePath, $"assets/survival/blocktypes/wood/trough-{size}.json")))["attributes"];
        AccessTools.Field(typeof(CollectibleObject), "api").SetValue(block, api);
        block.init();
        trough.Block = block;
        trough.Api = api;
        trough.Pos = selection.Position;
        trough.Inventory.Api = api;
        var slot = trough.Inventory[0];
        var rules = block.contentConfigs;
        ItemStack Stack(string path, int count) => new(ItemFor(path), count);
        bool Feed(ItemStack stack) { hand.Itemstack = stack; return block.OnBlockInteractStart(world, player, selection); }
        var ryeRule = rules.Single(c => c.Code == "rye");
        var perFill = ryeRule.QuantityPerFillLevel;
        var capacity = perFill * ryeRule.MaxFillLevels;

        var legacy = Stack("grain-rye", perFill);
        legacy.Attributes.SetString(key, "{}");
        Require(Feed(legacy) && slot.StackSize == perFill && hand.Empty && !slot.Itemstack!.Attributes.HasAttribute(key),
            "Legacy rye refused or retained an empty record");
        var dirty = Stack("grain-rye", perFill + 1);
        PathogenMetadata.Write(dirty, new Dictionary<string, double> { ["ecoli"] = .6 });
        Require(Feed(dirty) && slot.StackSize == 2 * perFill && hand.StackSize == 1, "Trough top-up quantity");
        Require(Math.Abs(PathogenMetadata.Read(slot.Itemstack!)["ecoli"] - .3) < 1e-10
            && PathogenMetadata.Read(hand.Itemstack!)["ecoli"] == .6, "Top-up lost dose or modified source remainder");
        var help = block.placeInteractionHelp.Single();
        Require(help.GetMatchingStacks!(help, selection, null!).Any(s => s.Collectible.Code.Path == "grain-rye"),
            "Stored contaminated rye hidden from native interaction help");
        Require(!slot.Itemstack!.Equals(world, Stack("grain-rye", perFill), GlobalConstants.IgnoredStackAttributes),
            "Inventory equality ignored real contamination");
        var clean = new DummySlot(Stack("grain-rye", perFill));
        Require(slot.CanHold(clean) && slot.CanTakeFrom(clean) && clean.TryPutInto(world, slot, perFill) == perFill,
            "Native inventory transfer refused valid feed");
        Require(Math.Abs(PathogenMetadata.Read(slot.Itemstack)["ecoli"] - .2) < 1e-10, "Automated fill lost dose");

        Require(!Feed(Stack("vegetable-carrot", perFill)) && hand.StackSize == perFill, "Mixed different feed");
        var foreign = Stack("grain-rye", perFill);
        foreign.Attributes.SetInt("other:quality", 1);
        Require(!Feed(foreign) && !slot.CanHold(hand), "Ignored another mod's attribute");
        slot.Itemstack.StackSize = capacity;
        var topUp = Stack("grain-rye", perFill);
        Require(!Feed(topUp) && slot.StackSize == capacity && hand.StackSize == perFill
            && Math.Abs(PathogenMetadata.Read(slot.Itemstack)["ecoli"] - .2) < 1e-10, "Full trough changed on top-up");
        slot.Itemstack = null;
        if (perFill > 1) Require(!Feed(Stack("grain-rye", 1)) && slot.Empty, "Accepted short fill");
        Require(!Feed(Stack("fruit-redapple", 10)) && slot.Empty, "Added unsupported fresh fruit");
        var carrot = Stack("vegetable-carrot", 5);
        PathogenMetadata.Write(carrot, new Dictionary<string, double> { ["shigella"] = .5 });
        Require(Feed(carrot) && PathogenMetadata.Read(slot.Itemstack!)["shigella"] == .5, "First fill lost dose");
        slot.Itemstack = null;
        var mash = Stack("pressedmash-redapple", 4);
        mash.Attributes.SetString(key, "{}");
        Require(Feed(mash), "Wildcard mash refused");

        var required = ryeRule.Content.ResolvedItemStack!;
        required.Attributes.SetString(key, """{"ecoli":0.8}""");
        Require(ItemSlotTrough.getContentConfig(world, rules, new DummySlot(dirty)) is null, "Explicit feed attribute bypassed");
        Require(ItemSlotTrough.getContentConfig(world, rules, new DummySlot(required.Clone())) == ryeRule, "Required feed refused");
        required.Attributes.RemoveAttribute(key);
        foreach (var record in new[] { "{}", """{"ecoli":0}""", """{"ecoli":0.6}""", "invalid" })
        {
            var old = Stack("grain-rye", 2);
            old.Attributes.SetString(key, record);
            old.Attributes.SetInt("other:quality", 3);
            var loaded = new ItemStack(old.ToBytes());
            var expected = record is "{}" or """{"ecoli":0}""" ? null : record;
            Require(loaded.Attributes.GetString(key) == expected && loaded.Attributes.GetInt("other:quality") == 3,
                "Loading old inventory failed to preserve data: " + record);
        }
        PathogenMetadata.Write(dirty, PathogenLoads.Empty);
        Require(!dirty.Attributes.HasAttribute(key), "Clearing a dose left an empty record");
        var blocked = ItemFor("grain-rye");
        blocked.CollectibleBehaviors = [new NoMerge(blocked)];
        var tagged = Stack("grain-rye", 2);
        PathogenMetadata.Write(tagged, new Dictionary<string, double> { ["ecoli"] = .1 });
        Require(blocked.GetMergableQuantity(dirty, tagged, EnumMergePriority.DirectMerge) == 0,
            "Pathogen merge bypassed a collectible behavior");
    }

    private sealed class NoMerge(CollectibleObject collectible) : CollectibleBehavior(collectible)
    {
        public override int GetMergableQuantity(ItemStack sink, ItemStack source, EnumMergePriority priority, ref EnumHandling handling)
        {
            handling = EnumHandling.PreventDefault;
            return 0;
        }
    }

    private static void Require(bool result, string failure) { if (!result) throw new Exception(failure); }
}
