using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

internal static class LegacyFirepitChecks
{
    internal static void Run()
    {
        var registry = new Dictionary<AssetLocation, Block>();
        Block? cell = null;
        BlockEntityFirepit? pit = null;
        var exchanges = 0;
        var blocks = (IBlockAccessor)RoutingProxy.Make(typeof(IBlockAccessor), (method, args) =>
        {
            if (method.Name == "GetBlock") return cell;
            if (method.Name == "GetBlockEntity") return pit;
            if (method.Name != "ExchangeBlock") throw new Exception(method.Name);
            cell = registry.Values.Single(b => b.Id == (int)args![0]!);
            pit!.OnExchanged(cell);
            exchanges++;
            return null;
        });
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (method, args) => method.Name switch
        {
            "get_Side" => EnumAppSide.Server,
            "get_BlockAccessor" => blocks,
            "GetBlock" when args![0] is AssetLocation code => registry.GetValueOrDefault(code),
            "GetBlock" => registry.Values.Single(b => b.Id == (int)args![0]!),
            _ => null
        });
        var api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (method, _) => method.Name == "get_World" ? world : null);
        if (LegacyFirepitMigration.Attach(world) != null) throw new Exception("Installed migration in a fresh world.");
        var states = new[] { "cold", "lit", "extinct" };
        foreach (var state in states)
        {
            var old = new Block { Code = new("vsslssmod:stonefirepit-" + state), BlockId = 40 + registry.Count, IsMissing = true };
            var native = new BlockFirepit { Code = new("game:firepit-" + state), BlockId = 10 + registry.Count };
            registry.Add(old.Code, old);
            registry.Add(native.Code, native);
        }
        using var migration = LegacyFirepitMigration.Attach(world) ?? throw new Exception("Missing legacy migration.");
        foreach (var state in states)
        {
            var old = registry[new("vsslssmod:stonefirepit-" + state)];
            var native = registry[new("game:firepit-" + state)];
            var stack = new ItemStack(old, 3);
            stack.Attributes.SetInt("test", 17);
            if (!stack.ResolveBlockOrItem(world) || stack.Block != native || stack.Id != native.Id
                || stack.StackSize != 3 || stack.Attributes.GetInt("test") != 17)
                throw new Exception("Lost saved firepit stack or metadata: " + state);

            var saved = new TreeAttribute();
            new BlockEntityFirepit { Block = native, Pos = new BlockPos(7, 8, 9, 0) }.ToTreeAttributes(saved);
            saved.SetString("blockCode", old.Code.ToShortString());
            saved.SetInt("vsslssmodStoneRingStones", 12);
            saved.SetFloat("fuelBurnTime", state == "lit" ? 45 : 0);
            saved.SetFloat("oreCookingTime", 18);
            saved.SetFloat("furnaceTemperature", 320);
            pit = new BlockEntityFirepit { Block = old };
            pit.FromTreeAttributes(saved, world);
            pit.Inventory[2].Itemstack = new ItemStack(new Item { ItemId = 13, Code = new("game:charcoal") }, 4);
            var inventory = pit.Inventory;
            var before = exchanges;
            cell = native;
            LegacyFirepitMigration.RestorePlaced(pit, api);
            if (exchanges != before) throw new Exception("Stale entity replaced a different block.");
            cell = old;
            LegacyFirepitMigration.RestorePlaced(pit, api);
            LegacyFirepitMigration.RestorePlaced(pit, api);
            var after = new TreeAttribute();
            pit.ToTreeAttributes(after);
            if (exchanges != before + 1 || cell != native || pit.Block != native || pit.BurnDurationModifier != 1
                || pit.Inventory != inventory || inventory[2].StackSize != 4 || after.HasAttribute("vsslssmodStoneRingStones")
                || after.GetString("blockCode") != native.Code.ToShortString()
                || after.GetFloat("fuelBurnTime") != saved.GetFloat("fuelBurnTime")
                || after.GetFloat("oreCookingTime") != 18 || after.GetFloat("furnaceTemperature") != 320)
                throw new Exception("Firepit state changed during migration: " + state);
        }
        Console.WriteLine("PASS legacy firepits: native states, saved stacks, inventory, cooking progress and fuel");
    }
}
