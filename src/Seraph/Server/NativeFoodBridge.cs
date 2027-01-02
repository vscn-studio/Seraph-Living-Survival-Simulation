using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

/// <summary>Observe confirmed inventory removal, native remaining-serving differences and actual liquid units.</summary>
internal sealed class NativeFoodBridge : IDisposable
{
    private static ICoreServerAPI? serverApi;
    private static readonly HashSet<string> reportedRecipes = new(StringComparer.Ordinal);
    internal NativeFoodBridge(ICoreServerAPI api) : this() { serverApi = api; reportedRecipes.Clear(); }
    private readonly Harmony harmony = new("vsslssmod.food");
    [ThreadStatic] private static DrinkContext? drink;
    private sealed record SolidContext(ItemStack Stack, int Count, FoodDose Dose);
    private sealed record DrinkContext(EntityAgent Entity, FoodDose PerLitre, float UnitsPerLitre);
    private sealed record MealContext(FoodDose Dose, float Remaining);
    internal NativeFoodBridge()
    {
        RusticFoodBridge.Install(harmony);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityFruitPress), "updateSqueezeRel"),
            postfix: new(typeof(NativeFoodBridge), nameof(CompressOil)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityFruitPress), "onTick100msServer"),
            postfix: new(typeof(NativeFoodBridge), nameof(FinishOilTransfer)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityFruitPress), "convertDryMash"),
            prefix: new(typeof(NativeFoodBridge), nameof(CountOilcakes)),
            postfix: new(typeof(NativeFoodBridge), nameof(RestoreOilcakes)));
        harmony.Patch(AccessTools.Method(typeof(EntityBehaviorHarvestable), nameof(EntityBehaviorHarvestable.GenerateDrops)),
            transpiler: new(typeof(NativeFoodBridge), nameof(HarvestRolls)));
        // Butchering replaces hook contents directly, bypassing native preservation.
        var hook = AccessTools.TypeByName("Butchering.src.common.blockentity.BlockEntityMeatHook");
        var smoke = hook is null ? null : AccessTools.DeclaredMethod(hook, "smokeContents", [typeof(float)]);
        if (smoke is not null)
            harmony.Patch(smoke, prefix: new(typeof(NativeFoodBridge), nameof(SmokingStart)),
                postfix: new(typeof(NativeFoodBridge), nameof(SmokingStop)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), "OnTransitionNow"),
            postfix: new(typeof(NativeFoodBridge), nameof(PreservedComposition)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BarrelRecipe), "CarryOverFreshness"),
            postfix: new(typeof(NativeFoodBridge), nameof(BarrelPreserved)));
        harmony.Patch(AccessTools.Method(typeof(CollectibleObject), "CarryOverFreshness",
            [typeof(ICoreAPI), typeof(ItemSlot[]), typeof(ItemStack[]), typeof(TransitionableProperties)]),
            postfix: new(typeof(NativeFoodBridge), nameof(ProcessedComposition)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), "tryEatStop"),
            prefix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(SolidStart)),
            postfix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(SolidStop)));
        // Native pickup/give is the one server-side edge shared by ground pickup,
        // inventory transfers and commands. Credit a spoiled item once here so
        // carrying/contact does not depend on a client-only interaction callback.
        harmony.Patch(AccessTools.Method(typeof(EntityPlayer), nameof(EntityPlayer.TryGiveItemStack), [typeof(ItemStack)]),
            postfix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(ItemReceived)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockMeal), "Consume"),
            prefix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(MealStart)),
            postfix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(MealStop)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockLiquidContainerBase), "tryEatStop"),
            prefix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(DrinkStart)),
            finalizer: new HarmonyMethod(typeof(NativeFoodBridge), nameof(DrinkStop)));
        harmony.Patch(AccessTools.Method(typeof(BlockLiquidContainerBase), "TryTakeLiquid", [typeof(ItemStack), typeof(float)]),
            postfix: new HarmonyMethod(typeof(NativeFoodBridge), nameof(LiquidRemoved)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), "OnCreatedByCrafting"),
            postfix: new(typeof(NativeFoodBridge), nameof(Crafted)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockCookingContainer), "DoSmelt"),
            prefix: new(typeof(NativeFoodBridge), nameof(CookingStart)),
            postfix: new(typeof(NativeFoodBridge), nameof(Cooked)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockPie), nameof(BlockPie.OnBaked)),
            postfix: new(typeof(NativeFoodBridge), nameof(Baked)));
    }

    // Vanilla truncates litres * returnStack (e.g. 0.29 * 100 becomes 28).
    // Only correct completed seed batches, after the press itself has emitted cake.
    private static void CountOilcakes(BlockEntityFruitPress __instance, out int __state)
    {
        __state = 0;
        if (__instance.MashSlot.Itemstack is not { Collectible.Code.Domain: "vsslssmod" } mash
            || !mash.Collectible.Code.Path.StartsWith("oilmash-", StringComparison.Ordinal)) return;
        var units = mash.ItemAttributes["juiceableProperties"]["returnStack"]["stacksize"].AsInt();
        __state = (int)Math.Round(mash.Attributes.GetDouble("juiceableLitresTransfered") * units);
    }

    private static void RestoreOilcakes(BlockEntityFruitPress __instance, int __state)
    {
        if (__state > 0 && __instance.MashSlot.Itemstack is { Collectible.Code.Domain: "vsslssmod",
            Collectible.Code.Path: "oilcake" } cake && cake.StackSize == __state - 1)
            cake.StackSize = __state;
    }

    private static bool IsOilMash(AssetLocation code) => (code.Domain, code.Path) is
        ("pemmican", "pressedmash-corn") or ("game", "pressedmash-olive") or ("cottageindustry", "oilcake-flax")
        or ("vsslssmod", "oilmash-soybean" or "oilmash-sunflower" or "oilmash-peanut");

    // A sub-unit remainder keeps the press marking itself dirty every tick even
    // after the last 10 mL has entered the bucket. Match vanilla's dry cutoff.
    private static void FinishOilTransfer(BlockEntityFruitPress __instance, ref double ___squeezedLitresLeft,
        ref int ___dryStackSize)
    {
        if (___squeezedLitresLeft >= .009999 || __instance.MashSlot.Itemstack is not { } mash
            || !IsOilMash(mash.Collectible.Code) || mash.Attributes.GetDouble("juiceableLitresLeft") >= .009999
            || mash.Attributes.GetDouble("juiceableLitresTransfered") < .009999) return;
        ___squeezedLitresLeft = 0;
        mash.Attributes.SetDouble("juiceableLitresLeft", 0);
        // Vanilla rolls dry solids per litre. Preserve a cake for small milled
        // batches that lack a separate returnStack and would round down to zero.
        if (mash.Collectible.Code.Domain is "game" or "cottageindustry")
            ___dryStackSize = Math.Max(1, ___dryStackSize);
    }

    // The press derives mash height from liquid yield. Small oil batches give
    // only a few cL, so the native piston would never touch them.
    // At full travel allow contact without increasing the recorded oil volume.
    private static void CompressOil(BlockEntityFruitPress __instance, RunningAnimation? anim,
        double ___screwPercent, ref double ___pressSqueezeRel)
    {
        if (anim is null || ___screwPercent != 0 || ___pressSqueezeRel < 1
            || __instance.MashSlot.Itemstack is not { } mash || !IsOilMash(mash.Collectible.Code)
            || mash.Attributes.GetDouble("juiceableLitresLeft") < .009999) return;
        ___pressSqueezeRel = Math.Min(.5, mash.Attributes.GetDouble("squeezeRel", 1));
        mash.Attributes.SetDouble("squeezeRel", ___pressSqueezeRel);
    }

    // Keep the minimum local to the animal harvest roll, before native stack splitting and persistence.
    private static IEnumerable<CodeInstruction> HarvestRolls(IEnumerable<CodeInstruction> instructions)
    {
        var roll = AccessTools.Method(typeof(BlockDropItemStack), nameof(BlockDropItemStack.GetNextItemStack), [typeof(float)]);
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(roll))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeFoodBridge), nameof(HarvestDrop));
            }
            yield return instruction;
        }
    }

    private static ItemStack? HarvestDrop(BlockDropItemStack drop, float multiplier, EntityBehaviorHarvestable harvest)
    {
        var stack = drop.GetNextItemStack(multiplier);
        if (stack is not null || drop.ResolvedItemstack is not { } template || drop.Quantity.avg <= 0
            || !FoodCalibration.IsRawMeat(template.Collectible.Code.ToString())
            || harvest.entity.Properties.Server?.BehaviorsAsJsonObj?.Any(b => b["seraphMeatYield"].AsBool()) != true)
            return stack;
        var minimum = template.Clone();
        minimum.StackSize = 1;
        return minimum;
    }

    private static ServerCoordinator? Owner(EntityAgent entity) => entity.World.Side == EnumAppSide.Server
        && entity.World.Api.ModLoader.GetModSystem<SeraphModSystem>().Server is { } server && server.OwnsPhysiology(entity) ? server : null;
    private static bool SolidStart(float secondsUsed, ItemSlot slot, EntityAgent byEntity, out SolidContext? __state)
    {
        __state = null;
        if (secondsUsed < .95f || slot.Itemstack is not { } stack || Owner(byEntity) is not { } owner
            || stack.Collectible.GetNutritionProperties(byEntity.World, stack, byEntity) is null) return true;
        var dose = owner.FoodComposition(stack, 1);
        if (owner.FoodCapacity(byEntity, dose) < 1 - 1e-6) return false;
        __state = new(stack.Clone(), stack.StackSize, dose); return true;
    }
    private static void SolidStop(ItemSlot slot, EntityAgent byEntity, SolidContext? __state)
    {
        if (__state is null || Owner(byEntity) is not { } owner) return;
        var same = slot.Itemstack?.Collectible == __state.Stack.Collectible;
        var removed = __state.Count - (same ? slot.StackSize : 0);
        // Base tryEatStop consumes exactly one; EatenStack replacement can replace the final item.
        if (removed == 1) owner.CreditFood(byEntity, __state.Dose);
    }
    private static void ItemReceived(EntityPlayer __instance, ItemStack itemstack, bool __result)
    {
        if (!__result || itemstack is null || Owner(__instance) is not { } owner) return;
        owner.CreditSpoilageContact(__instance, itemstack);
    }
    private static void MealStart(BlockMeal __instance, IWorldAccessor world, IPlayer eatingPlayer, ItemSlot inSlot,
        ItemStack[] contentStacks, float remainingServings, bool mulwithStackSize, out MealContext? __state)
    {
        __state = null;
        if (Owner(eatingPlayer.Entity) is not { } owner || inSlot.Itemstack is not { } meal || !float.IsFinite(remainingServings) || remainingServings <= 0) return;
        var dose = owner.MealComposition(world, meal, contentStacks ?? [], mulwithStackSize);
        // Native Consume calculates its returned fraction from the fullness compatibility tree.
        // Bound this fraction using our capacity, without altering remainingServings/recipe contents.
        var multipliers = __instance.GetNutritionHealthMul(null, inSlot, eatingPlayer.Entity);
        // Native satiety multipliers determine the eaten fraction only; they never create ingredient mass.
        var props = BlockMeal.GetContentNutritionProperties(world, inSlot, contentStacks, eatingPlayer.Entity, mulwithStackSize, multipliers[0], multipliers[1]);
        var sat = props.Where(p => p is not null).Sum(p => p.Satiety);
        var hunger = eatingPlayer.Entity.GetBehavior<EntityBehaviorHunger>();
        if (hunger is not null && sat > 0)
            hunger.Saturation = hunger.MaxSaturation - (float)(Math.Max(1, sat) * owner.FoodCapacity(eatingPlayer.Entity, dose));
        __state = new(dose, remainingServings);
    }
    private static void MealStop(IPlayer eatingPlayer, float __result, MealContext? __state)
    {
        if (__state is null || Owner(eatingPlayer.Entity) is not { } owner) return;
        var fraction = __state.Remaining - __result;
        if (float.IsFinite(fraction) && fraction > 0 && fraction <= Math.Min(1, __state.Remaining) + 1e-5)
            owner.CreditFood(eatingPlayer.Entity, __state.Dose, fraction);
        owner.ProjectPhysiology(eatingPlayer.Entity);
    }
    private static bool DrinkStart(BlockLiquidContainerBase __instance, float secondsUsed, ItemSlot slot, EntityAgent byEntity, out DrinkContext? __state)
    {
        __state = drink;
        if (secondsUsed < .95 || slot.Itemstack is null || Owner(byEntity) is not { } owner) return true;
        var liquid = __instance.GetContent(slot.Itemstack);
        if (liquid is null || World.WaterQuality.IsWater(liquid)) return true;
        var props = BlockLiquidContainerBase.GetContainableProps(liquid);
        if (props is null || props.ItemsPerLitre <= 0) return true;
        var dose = owner.FoodComposition(liquid, 1, true);
        var portion = Math.Min(liquid.StackSize / (double)props.ItemsPerLitre, Math.Max(1 / props.ItemsPerLitre, __instance.DrinkPortionSize));
        var actual = new FoodDose(); actual.Add(dose, portion);
        if (owner.FoodCapacity(byEntity, actual) < 1 - 1e-6) return false;
        drink = new(byEntity, dose, props.ItemsPerLitre); return true;
    }
    private static void LiquidRemoved(ItemStack? __result)
    {
        if (drink is { } context && __result is { StackSize: > 0 } && Owner(context.Entity) is { } owner)
            owner.CreditFood(context.Entity, context.PerLitre, __result.StackSize / (double)context.UnitsPerLitre);
    }
    private static Exception? DrinkStop(Exception? __exception, DrinkContext? __state) { drink = __state; return __exception; }
    private static void Crafted(ItemSlot[] allInputSlots, ItemSlot outputSlot, IRecipeBase byRecipe)
    {
        if (outputSlot.Itemstack is not { StackSize: > 0 } output) return;
        try
        {
            if (serverApi?.ModLoader.GetModSystem<SeraphModSystem>()?.Server is { } owner)
                CraftedFoodNutrition.Capture(owner.FoodProfiles, allInputSlots, output, byRecipe);
            TransferCraftedFood(allInputSlots, output, byRecipe);
        }
        catch (Exception ex)
        {
            // A metadata observer must never interrupt another mod's crafting transaction.
            var key = byRecipe?.GetType().FullName ?? "null";
            if (reportedRecipes.Count < 64 && reportedRecipes.Add(key))
                serverApi?.Logger.Warning("[vsslssmod] Crafting food metadata skipped for {0}: {1}", key, ex.Message);
        }
    }
    private static void TransferCraftedFood(ItemSlot[] allInputSlots, ItemStack output, IRecipeBase byRecipe)
    {
        // Toolsmith intentionally passes synthetic GridRecipes without ingredients.
        // Test edibility BEFORE touching the recipe (its property getter can throw).
        if (output.Collectible is not BlockMeal and not BlockPie
            && output.Collectible.NutritionProps is null
            && (serverApi is null || output.Collectible.GetNutritionProperties(serverApi.World, output, null) is null)) return;
        var agents = Core.Framework.PathogenLoads.Empty;
        var ingredients = byRecipe.RecipeIngredients.ToArray();
        if (ingredients.Length == 0 || ingredients.Any(i => i is null)) return;
        var remaining = ingredients.Select(i => i.ConsumeProperties.Consume ? i.Quantity : 0).ToArray();
        foreach (var slot in allInputSlots)
        {
            if (slot.Itemstack is not { } input) continue;
            var available = input.StackSize;
            for (var i = 0; i < remaining.Length && available > 0; i++)
            {
                var ingredient = ingredients[i];
                if (ingredient is null || !ingredient.ConsumeProperties.Consume || remaining[i] <= 0
                    || !ingredient.SatisfiesAsIngredient(input)) continue;
                var used = Math.Min(available, remaining[i]);
                agents = Core.Framework.PathogenLoads.Add(agents, Core.Framework.PathogenLoads.Scale(
                    World.PathogenMetadata.Read(input), used));
                available -= used; remaining[i] -= used;
            }
        }
        if (remaining.Any(n => n > 0)) return; // Incomplete mapping cannot prove the consumed quantities.
        World.PathogenMetadata.Write(output, Core.Framework.PathogenLoads.Scale(agents, 1d / output.StackSize));
    }
    private static void SmokingStart(BlockEntityDisplay __instance, out ItemStack?[]? __state)
    {
        __state = null;
        if (__instance.Api.Side != EnumAppSide.Server) return;
        __state = __instance.Inventory.Select(slot => slot.Itemstack is { } input
            && CraftedFoodNutrition.Read(input) is not null ? input : null).ToArray();
    }
    private static void SmokingStop(BlockEntityDisplay __instance, ItemStack?[]? __state)
    {
        if (__state is null || serverApi?.ModLoader.GetModSystem<SeraphModSystem>()?.Server is not { } owner) return;
        if (TransferSmokedComposition(owner.FoodProfiles, __instance.Inventory, __state)) __instance.MarkDirty(true);
    }
    internal static bool TransferSmokedComposition(FoodCatalog catalog, InventoryBase inventory, ItemStack?[] inputs)
    {
        var changed = false;
        for (var i = 0; i < Math.Min(inputs.Length, inventory.Count); i++)
        {
            if (inputs[i] is not { } input || inventory[i].Itemstack is not { } output
                || ReferenceEquals(input, output) || CraftedFoodNutrition.Read(output) is not null
                || input.ItemAttributes?["transformsWhenSmoked"].AsString() != output.Collectible.Code.ToString()) continue;
            CraftedFoodNutrition.Transfer(catalog, input, output);
            changed |= CraftedFoodNutrition.Read(output) is not null;
        }
        return changed;
    }
    private static void PreservedComposition(ItemSlot slot, TransitionableProperties props, ItemStack? __result)
    {
        if (slot.Itemstack is not { } input || __result is null) return;
        // Native transitions create a fresh stack even when no heat was applied.
        if (props.Type is EnumTransitionType.Dry or EnumTransitionType.Cure or EnumTransitionType.Ripen
            && props.TransitionRatio == 1 && input.StackSize == __result.StackSize
            && __result.Collectible.NutritionProps is not null)
            CarrySurfaceLoad(input, __result);
        if (serverApi?.ModLoader.GetModSystem<SeraphModSystem>()?.Server is { } owner)
            CraftedFoodNutrition.Transfer(owner.FoodProfiles, input, __result);
    }
    private static void CarrySurfaceLoad(ItemStack input, ItemStack output)
    {
        if (!output.Attributes.HasAttribute(World.PathogenMetadata.Key)
            && input.Attributes[World.PathogenMetadata.Key] is { } load)
            output.Attributes[World.PathogenMetadata.Key] = load.Clone();
    }
    private static void BarrelPreserved(BarrelRecipe __instance, ItemStack mixedStack, ItemSlot[] inputSlots)
    {
        // TryCraftNow calls this on the finished batch before replacing the
        // input slots. Each of these recipes preserves one solid per output.
        if (__instance.Code is not ("curedmeat" or "pickledvegetable" or "legume" or "curedsmokedmeat"
            or "curedprimemeat" or "pickled-potato" or "pickled-potato2" or "pickledmushroom")) return;
        foreach (var slot in inputSlots)
            if (slot.Itemstack is { } food && food.StackSize == mixedStack.StackSize
                && food.Collectible.Code.ToString() is not ("game:salt" or "game:brineportion"))
                CarrySurfaceLoad(food, mixedStack);
    }
    private static void ProcessedComposition(ItemSlot[] inputSlots, ItemStack[] outStacks)
    {
        if (inputSlots.Length == 1 && outStacks.Length == 1 && inputSlots[0].Itemstack is { } input
            && outStacks[0] is { } output && serverApi?.ModLoader.GetModSystem<SeraphModSystem>()?.Server is { } owner)
            CraftedFoodNutrition.Transfer(owner.FoodProfiles, input, output);
    }
    private sealed record CookingState(ItemStack? Input, ItemStack? Output);
    private static void CookingStart(ItemSlot inputSlot, ItemSlot outputSlot, out CookingState __state)
        => __state = new(inputSlot.Itemstack, outputSlot.Itemstack);
    // Both ovens call OnBaked after creating the new stack. The dish still shares
    // ingredient stacks with the input. Detach them before cleaning the finished food.
    internal static void Baked(ICoreAPI ___api, ItemStack oldStack, ItemStack newStack)
    {
        if (___api.Side != EnumAppSide.Server || ReferenceEquals(oldStack, newStack)) return;
        if (FoodCatalog.BakeLevel(newStack) < 2)
        {
            CarrySurfaceLoad(oldStack, newStack);
            return;
        }
        if (newStack.Attributes["contents"] is { } contents)
            newStack.Attributes["contents"] = contents.Clone();
        Sterilize(___api.World, newStack);
        if (newStack.Block is not BlockPie) RusticFoodBridge.CleanRoastExtras(___api.World, newStack);
    }

    internal static void Sterilize(IWorldAccessor world, ItemStack? output)
    {
        if (output is null) return;
        if (output.Collectible is BlockContainer container)
        {
            var contents = container.GetContents(world, output);
            foreach (var stack in contents ?? []) Sterilize(world, stack);
            container.SetContents(output, contents);
        }
        World.PathogenMetadata.Write(output, Core.Framework.PathogenLoads.Empty);
    }
    private static void Cooked(IWorldAccessor world, ISlotProvider cookingSlotsProvider,
        ItemSlot inputSlot, ItemSlot outputSlot, CookingState __state)
    {
        // Invalid recipes return without changing either slot. Never sterilize an existing meal then.
        if (!ReferenceEquals(outputSlot.Itemstack, __state.Output)) Sterilize(world, outputSlot.Itemstack);
        if (inputSlot.Itemstack is not null && !ReferenceEquals(inputSlot.Itemstack, __state.Input))
        {
            Sterilize(world, inputSlot.Itemstack);
            foreach (var slot in cookingSlotsProvider.Slots) Sterilize(world, slot.Itemstack);
        }
    }
    public void Dispose() { harmony.UnpatchAll("vsslssmod.food"); serverApi = null; reportedRecipes.Clear(); }
}
