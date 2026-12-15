using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.World;

/// <summary>Cottage controls capacity, vessel splitting, recipes, taps and persistence.
/// Each binding identifies the liquid field and the operations that bypass vanilla transfers.</summary>
internal sealed class CottageWaterCompatibility : IDisposable
{
    private static readonly Dictionary<Type, Binding> bindings = [];
    private readonly List<Binding> attached = [];
    [ThreadStatic] private static Transfer? active;

    private sealed class Binding(Type type, FieldInfo? parent, FieldInfo liquid, Harmony harmony)
    {
        internal readonly Type Type = type;
        internal readonly Harmony Harmony = harmony;
        internal int Owners;
        private object Holder(BlockEntity entity) => parent is null ? entity : parent.GetValue(entity)!;
        internal ItemStack? Get(BlockEntity entity) => (ItemStack?)liquid.GetValue(Holder(entity));
        internal void Set(BlockEntity entity, ItemStack stack) => liquid.SetValue(Holder(entity), stack);
    }

    private sealed class Transfer(BlockEntity entity, Binding binding, WaterTransfer plan, ItemStack? stored)
    {
        internal readonly Transfer? Previous = active;
        internal readonly BlockEntity Entity = entity;
        private bool committed;
        internal bool Accepts(ItemStack current) => !committed && ReferenceEquals(current, stored);

        internal void Commit()
        {
            if (committed) return;
            var current = binding.Get(Entity);
            if (!WaterQuality.IsWater(current)) return;
            var added = current!.StackSize - plan.BeforeCount;
            // CatchRain can notify a roof change before any water actually enters.
            if (added <= 0) return;
            var result = plan.Result(added) ?? throw new InvalidOperationException("Unexpected Cottage water quantity.");
            binding.Set(Entity, result);
            committed = true;
        }
    }

    internal CottageWaterCompatibility(ICoreAPI api)
    {
        var mod = api.ModLoader.GetMod("cottageindustry");
        if (mod is null) return;
        // Bind independently so a changed silo API cannot disable vats (or vice versa).
        Attach("vat", "BETreadingVat", "C", "Juice", "SoakChanged", "SoakInteract",
            [typeof(IPlayer), typeof(ItemSlot)], "AddRain", [typeof(double)]);
        Attach("silo", "BESiloBase", null, "Liquid", "Changed", "TryPourIn",
            [typeof(IPlayer), typeof(ItemSlot), typeof(BlockLiquidContainerBase), typeof(ItemStack)], "CatchRain", []);

        void Attach(string name, string entity, string? parentName, string field, string changed,
            string held, Type[] heldArgs, string rain, Type[] rainArgs)
        {
            try
            {
                var type = mod.Systems.Select(system => system.GetType().Assembly.GetType("CottageIndustry." + entity))
                    .FirstOrDefault(t => t is not null) ?? throw new TypeLoadException(entity);
                if (!bindings.TryGetValue(type, out var binding))
                {
                    var parent = parentName is null ? null : Field(type, parentName);
                    var liquid = Field(parent?.FieldType ?? type, field);
                    if (!typeof(BlockEntity).IsAssignableFrom(type) || parent?.FieldType.IsValueType == true
                        || liquid.FieldType != typeof(ItemStack) || liquid.IsInitOnly)
                        throw new InvalidOperationException("Unsupported storage field.");
                    var harmony = new Harmony("vsslssmod.cottagewater." + name);
                    binding = new Binding(type, parent, liquid, harmony);
                    bindings.Add(type, binding);
                    try
                    {
                        Patch(changed, [], typeof(void), nameof(BeforeChanged), notify: true);
                        Patch(held, heldArgs, typeof(bool), nameof(BeginHeld), compare: true);
                        Patch("AcceptPoured", [typeof(ItemStack), typeof(float)], typeof(int), nameof(BeginPoured), compare: true);
                        Patch(rain, rainArgs, typeof(void), rainArgs.Length == 0 ? nameof(BeginRain) : nameof(BeginMeasuredRain));
                    }
                    catch
                    {
                        harmony.UnpatchAll(harmony.Id);
                        bindings.Remove(type);
                        throw;
                    }

                    void Patch(string methodName, Type[] args, Type result, string prefix, bool compare = false, bool notify = false)
                    {
                        var method = AccessTools.DeclaredMethod(type, methodName, args);
                        if (method is null || method.IsStatic || method.ReturnType != result)
                            throw new MissingMethodException(type.FullName, methodName);
                        harmony.Patch(method, prefix: Hook(prefix),
                            transpiler: compare ? Hook(nameof(CompareWater)) : null,
                            finalizer: notify ? null : Hook(nameof(EndTransfer)));
                    }
                }
                binding.Owners++;
                attached.Add(binding);
                api.Logger.Notification("[vsslssmod] Cottage Industry {0} {1} water compatibility active.", mod.Info.Version, name);
            }
            catch (Exception ex)
            {
                api.Logger.Warning("[vsslssmod] Cottage Industry {0} {1} water compatibility inactive: {2}", mod.Info.Version, name, ex.Message);
            }
        }
    }

    private static HarmonyMethod Hook(string name) => new(typeof(CottageWaterCompatibility), name);
    private static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) is { IsStatic: false } field
        ? field : throw new MissingFieldException(type.FullName, name);

    private static bool Enabled(BlockEntity entity) => entity.Api is { } api && (api.Side == EnumAppSide.Client
        || api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig.Mode == "survival");

    private static bool BeginHeld(BlockEntity __instance, IPlayer __0, ItemSlot __1, ref bool __result, out Transfer? __state)
    {
        __state = null;
        if (!Enabled(__instance) || __1?.Itemstack?.Collectible is not BlockLiquidContainerBase container) return true;
        var source = container.GetContent(__1.Itemstack);
        if (!WaterQuality.IsWater(source) && !(source is null && WaterQuality.IsWater(Storage(__instance).Get(__instance)))) return true;
        if (!__instance.Api.World.Claims.TryAccess(__0, __instance.Pos, EnumBlockAccessFlags.Use))
        { __result = false; return false; }
        if (source is null || Begin(__instance, source, false, out __state)) return true;
        __result = true;
        return false;
    }

    private static bool BeginPoured(BlockEntity __instance, ItemStack __0, ref float __1, ref int __result, out Transfer? __state)
    {
        __state = null;
        if (!Enabled(__instance) || !WaterQuality.IsWater(__0)) return true;
        __result = 0;
        var units = WaterTransfer.Units(__0);
        if (__instance.Api.Side != EnumAppSide.Server || !float.IsFinite(__1) || __1 <= 0
            || units <= 0 || __0.StackSize <= 0) return false;
        // The caller debits the returned units. Cottage trusts the requested litres.
        __1 = Math.Min(__1, (float)(__0.StackSize / units));
        if (Math.Floor(__1 * units) > __0.StackSize) __1 = MathF.BitDecrement(__1);
        return Begin(__instance, __0, false, out __state);
    }

    private static bool BeginMeasuredRain(BlockEntity __instance, double __0, out Transfer? __state)
    {
        __state = null;
        if (!double.IsFinite(__0) || __0 <= 0 || __0 > WaterBatch.MaximumVolumeL) return false;
        return BeginRain(__instance, out __state);
    }

    private static bool BeginRain(BlockEntity __instance, out Transfer? __state)
    {
        __state = null;
        if (!Enabled(__instance)) return true;
        if (__instance.Api.Side != EnumAppSide.Server) return false;
        var current = Storage(__instance).Get(__instance);
        if (current is not null && !WaterQuality.IsWater(current)) return true; // Native dye/tannin dilution.
        var item = __instance.Api.World.GetItem(new AssetLocation("game:waterportion"));
        return item is not null && Begin(__instance, new ItemStack(item), true, out __state);
    }

    private static Binding Storage(BlockEntity entity)
    {
        for (var type = entity.GetType(); type is not null; type = type.BaseType)
            if (bindings.TryGetValue(type, out var binding)) return binding;
        throw new InvalidOperationException("Missing Cottage water binding.");
    }

    private static bool Begin(BlockEntity entity, ItemStack source, bool rain, out Transfer? state)
    {
        state = null;
        var binding = Storage(entity);
        var current = binding.Get(entity);
        if (current is not null && !WaterQuality.IsWater(current)) return true;
        if (entity.Api.Side == EnumAppSide.Client) return true;
        var world = entity.Api.World;
        var config = entity.Api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig;
        var ambient = WaterQuality.Ambient(world, entity.Pos);
        var supply = rain ? new WaterBatch { Source = "rain", TemperatureC = ambient,
            EntericHazardPerL = config.RainWaterHazardPerL } : null;
        var plan = WaterTransfer.Prepare(world, config, current, source, ambient, supply, rain);
        if (plan is null) return false;
        state = active = new Transfer(entity, binding, plan, current);
        return true;
    }

    private static IEnumerable<CodeInstruction> CompareWater(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var equals = AccessTools.Method(typeof(ItemStack), nameof(ItemStack.Equals),
            [typeof(IWorldAccessor), typeof(ItemStack), typeof(string[])]);
        var comparisons = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(equals))
            {
                // Only the first comparison checks liquid. SoakInteract's second
                // comparison belongs to solid ingredients and must remain native.
                if (comparisons++ == 0)
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CottageWaterCompatibility), nameof(LiquidEquals));
                }
            }
            yield return instruction;
        }
        var expected = __originalMethod.Name == "SoakInteract" ? 2 : 1;
        if (comparisons != expected) throw new InvalidOperationException("Cottage Industry liquid comparison changed.");
    }

    private static bool LiquidEquals(ItemStack current, IWorldAccessor world, ItemStack incoming, string[] ignored)
    {
        if (WaterQuality.IsWater(current) && WaterQuality.IsWater(incoming))
        {
            if (world.Side == EnumAppSide.Client) return WaterTransfer.Matches(current, incoming);
            if (active?.Accepts(current) == true)
                return true; // Already validated by Prepare. No other stack comparisons are relaxed.
        }
        return current.Equals(world, incoming, ignored);
    }

    private static void BeforeChanged(BlockEntity __instance)
    {
        if (active is { } state && ReferenceEquals(state.Entity, __instance)) state.Commit();
    }

    private static Exception? EndTransfer(Exception? __exception, Transfer? __state)
    {
        if (__state is null) return __exception;
        // Stream notifications are throttled. Commit even if Changed was skipped.
        try { __state.Commit(); return __exception; }
        finally { active = __state.Previous; }
    }

    public void Dispose()
    {
        foreach (var binding in attached)
        {
            if (--binding.Owners != 0) continue;
            binding.Harmony.UnpatchAll(binding.Harmony.Id);
            bindings.Remove(binding.Type);
        }
        attached.Clear();
    }
}
