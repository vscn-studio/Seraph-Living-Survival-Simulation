using System.Runtime.Loader;
using HarmonyLib;
using Seraph.Server;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

internal static class RusticCookingChecks
{
    internal static void Run(string dll)
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(dll));
        var onion = new Item { Code = new("game:vegetable-onion"), ItemId = 1, CollectibleBehaviors = [] };
        var calendar = (IGameCalendar)RoutingProxy.Make(typeof(IGameCalendar), (m, _) =>
            m.Name == "get_TotalHours" ? 1d : null);
        var now = 1000L;
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (m, _) => m.Name switch {
            "get_Calendar" => calendar, "get_ElapsedMilliseconds" => now, "GetItem" => onion, _ => null
        });
        var api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_Side" => EnumAppSide.Server, _ => null
        });
        using var bridge = new NativeFoodBridge();
        ItemStack Dish(string type, string code)
        {
            var block = (Block)Activator.CreateInstance(assembly.GetType("RusticCookery." + type, true)!)!;
            block.Code = new("rusticcookery:" + code);
            block.CollectibleBehaviors = [];
            AccessTools.Field(typeof(CollectibleObject), "api").SetValue(block, api);
            return new ItemStack(block);
        }
        ItemStack Ingredient()
        {
            var stack = new ItemStack(onion);
            PathogenMetadata.Write(stack, new Dictionary<string, double> { ["ecoli"] = .1 });
            return stack;
        }
        static bool Dirty(ItemStack stack) => PathogenMetadata.Read(stack).Count != 0;
        var raw = Dish("BlockRoast", "roast-raw");
        ((BlockMeal)raw.Block).SetContents(raw, [Ingredient()]);
        raw.Attributes.SetItemstack("liquid", Ingredient());
        raw.Attributes.SetItemstack("fatStack", Ingredient());
        var partial = Dish("BlockRoast", "roast-partbaked");
        var done = Dish("BlockRoast", "roast-perfect");
        ((IBakeableCallback)raw.Block).OnBaked(raw, partial);
        ((IBakeableCallback)partial.Block).OnBaked(partial, done);
        if (!Dirty(((BlockMeal)partial.Block).GetContents(world, partial).Single())
            || Dirty(((BlockMeal)done.Block).GetContents(world, done).Single())
            || Dirty(done.Attributes.GetItemstack("liquid")) || Dirty(done.Attributes.GetItemstack("fatStack")))
            throw new Exception("Rustic roast cleaned the wrong stage or missed retained ingredients.");

        foreach (var eggs in new[] { false, true })
        {
            var dish = Dish("BlockBraise", "braise");
            var inventory = new InventoryGeneric(1, "test-1", null) { Api = api };
            inventory[0].Itemstack = dish;
            dish.Attributes.SetFloat("fat", 1);
            dish.Attributes.SetItemstack("fatStack", Ingredient());
            dish.Attributes.SetBool("eggDish", eggs);
            dish.Attributes.SetLong("lastMs", now - 1000);
            if (!eggs)
            {
                dish.Attributes.SetItemstack("liquid", Ingredient());
                dish.Attributes.SetFloat("reduce", .9999f);
            }
            foreach (var key in new[] { "meat", "veg" })
            {
                var group = new TreeAttribute();
                group.SetInt("count", 1);
                group.SetFloat("p0", eggs ? .9999f : 1);
                group.SetItemstack("s0", Ingredient());
                dish.Attributes[key] = group;
            }
            var meat = dish.Attributes.GetTreeAttribute("meat").GetItemstack("s0");
            dish.Block.OnSmeltAttempt(inventory);
            if (!Dirty(meat)) throw new Exception("Cold dish sterilized.");
            dish.Block.SetTemperature(world, dish, 150);
            now += 1000;
            if (!dish.Block.OnSmeltAttempt(inventory) || Dirty(meat)
                || Dirty(dish.Attributes.GetTreeAttribute("veg").GetItemstack("s0"))
                || Dirty(dish.Attributes.GetItemstack("fatStack")) || !eggs && Dirty(dish.Attributes.GetItemstack("liquid")))
                throw new Exception("Rustic braise or eggs retained pathogens after cooking.");
            PathogenMetadata.Write(meat, new Dictionary<string, double> { ["ecoli"] = .2 });
            now += 1000;
            dish.Block.OnSmeltAttempt(inventory);
            if (!Dirty(meat)) throw new Exception("Finished dish repeatedly sterilized.");
        }
        Console.WriteLine("PASS installed Rustic Cookery roast, braise, egg and post-cooking contamination");
    }
}
