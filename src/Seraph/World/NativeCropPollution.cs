using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.World;

/// <summary>Uses cached regional values inside native growth; native nutrients and moisture still own growth.</summary>
internal sealed class NativeCropPollution : IDisposable
{
    private readonly Harmony harmony = new("vsslssmod.crops");
    private sealed class Cursor { internal double Seconds; }
    private static readonly ConditionalWeakTable<BlockEntityFarmland, Cursor> Cursors = new();
    private static readonly ConditionalWeakTable<EntityItem, Cursor> Rinses = new();
    internal NativeCropPollution()
    {
        harmony.Patch(AccessTools.Method(typeof(BlockEntityFarmland), "GetHoursForNextStage"),
            postfix: new(typeof(NativeCropPollution), nameof(Growth)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityFarmland), "beginIntervalledUpdate"),
            postfix: new(typeof(NativeCropPollution), nameof(Interval)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockCrop), "GetDrops"),
            postfix: new(typeof(NativeCropPollution), nameof(Harvest)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityFarmland), "OnBlockUnloaded"),
            postfix: new(typeof(NativeCropPollution), nameof(Unloaded)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityFarmland), "OnCropBlockBroken"),
            postfix: new(typeof(NativeCropPollution), nameof(Clear)));
    }
    private static void Growth(BlockEntityFarmland __instance, ref double __result)
    {
        // Regional chemistry is no longer an extra crop-growth modifier. Native
        // soil moisture and fertilizer rules remain the sole growth inputs.
    }
    private static void Interval(BlockEntityFarmland __instance, ref FarmlandFastForwardUpdate onInterval)
    {
        if (__instance.Api?.Side != EnumAppSide.Server) return;
        var original = onInterval;
        var now = WorldCalendarTime.Seconds(__instance.Api.World);
        var cursor = Cursors.GetValue(__instance, _ => new() { Seconds = now });
        var elapsed = Math.Max(0, now - cursor.Seconds);
        cursor.Seconds = now;
        // Native catch-up can contain offline intervals. Earn contamination only during observed loaded time.
        onInterval = (hours, climate, light, paused) => {
            if (!paused && elapsed > 0 && __instance.GetCrop() is not null)
            {
                var dt = Math.Min(elapsed, Math.Max(0, hours) / __instance.Api.World.Calendar.HoursPerDay * 86400);
                elapsed -= dt;
                var region = WaterQuality.RegionAt(__instance.Api.World, __instance.Pos);
                Write(__instance, CropSurfaceContamination.Advance(Read(__instance), region, dt));
            }
            original(hours, climate, light, paused);
        };
    }
    private static IReadOnlyDictionary<string, double> Read(BlockEntityFarmland soil)
    {
        try {
            var json = soil.CropAttributes.GetString(PathogenMetadata.Key, "{}");
            if (json.Length > 4096) return PathogenLoads.Empty;
            var map = JsonSerializer.Deserialize<Dictionary<string, double>>(json);
            return PathogenLoads.Valid(map) ? map! : PathogenLoads.Empty;
        } catch (JsonException) { return PathogenLoads.Empty; }
    }
    internal static IReadOnlyDictionary<string, double> ReadForInfo(BlockEntityFarmland soil) => Read(soil);
    internal static string InfoLevel(double total) => !double.IsFinite(total) || total <= 0 ? "crop-pollution-clean"
        : total < 0.1 ? "crop-pollution-low" : total < 0.35 ? "crop-pollution-moderate" : "crop-pollution-high";
    private static void Write(BlockEntityFarmland soil, IReadOnlyDictionary<string, double> map)
    {
        var normalized = map.Where(p => double.IsFinite(p.Value) && p.Value > PathogenLoads.StorageEpsilon)
            .ToDictionary(p => p.Key, p => Math.Clamp(p.Value, 0, 100), StringComparer.Ordinal);
        var previous = Read(soil);
        if (previous.Count == normalized.Count && previous.All(p => normalized.TryGetValue(p.Key, out var value)
                && Math.Abs(value - p.Value) <= PathogenLoads.StorageEpsilon)) return;
        if (normalized.Count == 0) soil.CropAttributes.RemoveAttribute(PathogenMetadata.Key);
        else soil.CropAttributes.SetString(PathogenMetadata.Key, JsonSerializer.Serialize(normalized));
        // CropAttributes are part of the farmland entity tree; dirty it so clients
        // receive the same accumulated load that is attached to harvested food.
        soil.MarkDirty();
    }
    private static void Harvest(IWorldAccessor world, Vintagestory.API.MathTools.BlockPos pos, ItemStack[] __result)
    {
        if (world.Side != EnumAppSide.Server || world.BlockAccessor.GetBlockEntity(pos.DownCopy()) is not BlockEntityFarmland soil) return;
        var agents = Read(soil);
        foreach (var stack in __result ?? [])
            if (CarriesCropLoad(stack, world)) PathogenMetadata.Write(stack, PathogenLoads.Add(PathogenMetadata.Read(stack), agents));
    }
    private static bool CarriesCropLoad(ItemStack? stack, IWorldAccessor world) => stack is not null
        && !stack.Collectible.Code.Path.StartsWith("seeds-", StringComparison.Ordinal)
        // Whole pineapple, pumpkin and raw cassava may lack an edible portion
        // until they are cut or processed. Keep the surface record on the harvest.
        && (CanRinse(stack.Collectible.Code) || stack.Collectible.GetNutritionProperties(world, stack, null) is not null);

    // Restrict washing to intact produce. Native nutrition categories also
    // include flour, cooked roots, pies, pickles and other prepared foods.
    internal static bool CanRinse(AssetLocation code) => code.Domain switch
    {
        "game" => code.Path is "pineapple" or "pumpkin-fruit-4" or "rawcassava-raw" or "cattailroot" or "papyrusroot"
            || code.Path.StartsWith("fruit-", StringComparison.Ordinal) && code.Path != "fruit-pineapple"
            || code.Path is "vegetable-carrot" or "vegetable-cabbage" or "vegetable-onion" or "vegetable-turnip"
                or "vegetable-parsnip" or "vegetable-bellpepper" or "vegetable-olive" or "vegetable-fennel"
                or "vegetable-bambooshoot" or "vegetable-soybean" or "vegetable-peanut"
            || code.Path.StartsWith("grain-", StringComparison.Ordinal)
            || code.Path.StartsWith("legume-", StringComparison.Ordinal),
        "pemmican" => code.Path is "vegetable-potato-raw" or "vegetable-corn-raw" or "vegetable-sugarbeet-raw" or "aloe" or "healbulb",
        "cottageindustry" => code.Path == "motleyapple",
        _ => false
    };

    internal static void RinseDropped(EntityItem item, float dt)
    {
        if (item.World?.Side != EnumAppSide.Server || !item.Alive || !float.IsFinite(dt) || dt <= 0) return;
        if (!item.FeetInLiquid && !item.Swimming)
        {
            if (Rinses.TryGetValue(item, out var previous)) previous.Seconds = 0;
            return;
        }
        if (item.Itemstack is not { StackSize: > 0, Collectible.Code: { } code } stack || !CanRinse(code)) return;
        var cursor = Rinses.GetOrCreateValue(item);
        cursor.Seconds += Math.Min(dt, 1);
        if (cursor.Seconds < 1) return;
        var elapsed = cursor.Seconds;
        cursor.Seconds = 0;
        var config = item.World.Api.ModLoader.GetModSystem<SeraphModSystem>().InteractionConfig;
        if (config.Mode != "survival" || WaterQuality.WorldSource(item.World, item.Pos.AsBlockPos, config) is not { } water) return;
        var old = PathogenMetadata.Read(stack);
        var next = CropSurfaceContamination.Rinse(old, water, elapsed);
        if (old.Count == next.Count && old.All(p => next.TryGetValue(p.Key, out var value)
            && Math.Abs(value - p.Value) <= PathogenLoads.StorageEpsilon)) return;
        PathogenMetadata.Write(stack, next);
        item.WatchedAttributes.MarkPathDirty("itemstack");
    }
    private static void Unloaded(BlockEntityFarmland __instance) => Cursors.Remove(__instance);
    private static void Clear(BlockEntityFarmland __instance)
    { __instance.CropAttributes.RemoveAttribute(PathogenMetadata.Key); Cursors.Remove(__instance); }
    public void Dispose() => harmony.UnpatchAll("vsslssmod.crops");
}
