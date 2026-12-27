using System.Text.Json;
using HarmonyLib;
using Seraph.World;
using Vintagestory.GameContent;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Seraph.Server;

/// <summary>Server-authoritative scent sampling and a narrow extension to native seek tasks.</summary>
internal sealed partial class ScentCoordinator : IDisposable
{
    private const double AbsorberRangeFactor = .35;
    private const string SaveKey = "vsslssmod:scent-v1";
    private const string PatchId = "vsslssmod.scent";
    private const int MaximumSavedNodes = 4096;
    private readonly ICoreServerAPI api;
    private readonly List<TrailNode> trails = [];
    private readonly Dictionary<string, (double LastAt, Vec3d Position)> lastNode = new(StringComparer.Ordinal);
    private readonly HashSet<string> carriers = new(StringComparer.Ordinal);
    private readonly Dictionary<long, double> animalCooldowns = [];
    private const string FuelKey = "vsslssmod-scent-fuel";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockEntityFirepit, Fuel> Fuels = new();
    private readonly long listener, motionListener;
    private Harmony? harmony;
    private double nextWeather;
    private bool disposed;
    private bool saveRejected;

    private sealed record TrailNode(string PlayerUid, double X, double Y, double Z, int Dimension,
        double CreatedHours, double LifetimeHours, double Range = 0, bool BloodSite = false, double WeatherLife = 0);
    private sealed record SaveEnvelope(string Format, int Schema, List<TrailNode> Nodes);
    private sealed record Fuel(double Strength);

    internal ScentCoordinator(ICoreServerAPI api)
    {
        this.api = api;
        current = this;
        Load();
        InstallSourceHooks();
        TrackSources();
        listener = api.Event.RegisterGameTickListener(Tick, 1000);
        motionListener = api.Event.RegisterGameTickListener(MotionTick, 100);
    }

    private void MotionTick(float dt)
    {
        if (disposed || api.World.Calendar == null) return;
        try
        {
            var now = api.World.ElapsedMilliseconds / 1000d;
            ReadGestures(now);
            MoveCarcasses(now);
            ResolveBites(now);
            ReapMoves(now);
            CheckStrides(now);
        }
        catch (Exception ex) { WarnSource(ex); }
    }

    private void Tick(float dt)
    {
        if (disposed || api.World.Calendar is null || !float.IsFinite(dt) || dt < 0) return;
        try { Sample(); }
        catch (Exception ex)
        {
            if (nextWarning > api.World.ElapsedMilliseconds) return;
            nextWarning = api.World.ElapsedMilliseconds + 60000;
            api.Logger.Warning("[vsslssmod] Skipping scent sample: {0}", ex);
        }
        finally { animals.Clear(); }
    }

    private void Sample()
    {
        var now = api.World.Calendar.TotalHours;
        var realSeconds = api.World.ElapsedMilliseconds / 1000d;
        trails.RemoveAll(node => node.CreatedHours + node.LifetimeHours <= now);
        if (realSeconds >= nextWeather)
        {
            RefreshWeather(now);
            nextWeather = realSeconds + ScentModel.DefaultTrailIntervalSeconds;
        }
        sources.Clear();
        carriers.Clear();
        if (lastNode.Count > api.World.AllOnlinePlayers.Length)
        {
            var online = api.World.AllOnlinePlayers.Select(p => p.PlayerUID).ToHashSet();
            foreach (var id in lastNode.Keys.Where(id => !online.Contains(id)).ToArray()) lastNode.Remove(id);
        }
        foreach (var player in api.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            var entity = player.Entity;
            if (entity is null || !entity.Alive || player.WorldData?.CurrentGameMode != EnumGameMode.Survival || ObserveFall(player.PlayerUID, entity, realSeconds)
                || !TryPlayerScent(player, out var range))
            {
                lastNode.Remove(player.PlayerUID);
                continue;
            }
            carriers.Add(player.PlayerUID);
            sources.Add(new(entity.Pos.X, entity.Pos.Y, entity.Pos.Z, entity.Pos.Dimension, SourceKind.Carrier, range, now, player.PlayerUID, entity.EntityId));
            if (!lastNode.TryGetValue(player.PlayerUID, out var previous))
            {
                lastNode[player.PlayerUID] = (realSeconds, entity.Pos.XYZ.Clone());
                continue;
            }
            if (realSeconds - previous.LastAt < ScentModel.DefaultTrailIntervalSeconds) continue;
            var dx = entity.Pos.X - previous.Position.X;
            var dy = entity.Pos.InternalY - previous.Position.Y;
            var dz = entity.Pos.Z - previous.Position.Z;
            if (dx * dx + dy * dy + dz * dz >= 1)
            {
                var life = TrailLife(entity.Pos.AsBlockPos);
                trails.Add(new(player.PlayerUID, entity.Pos.X, entity.Pos.Y, entity.Pos.Z, entity.Pos.Dimension,
                    now, life, range, WeatherLife: life));
                if (trails.Count > MaximumSavedNodes) trails.RemoveRange(0, trails.Count - MaximumSavedNodes);
                lastNode[player.PlayerUID] = (realSeconds, entity.Pos.XYZ.Clone());
            }
        }
        SampleWorld(realSeconds);
    }

    private void RefreshWeather(double now)
    {
        var weather = new Dictionary<(int, int, int, int), double>();
        for (var i = 0; i < trails.Count; i++)
        {
            var node = trails[i];
            if (node.BloodSite) continue;
            var pos = new BlockPos((int)node.X, (int)node.Y, (int)node.Z, node.Dimension);
            if (api.World.BlockAccessor.GetChunkAtBlockPos(pos) is null) continue;
            var key = (pos.dimension, pos.X >> 4, pos.Y >> 3, pos.Z >> 4);
            if (!weather.TryGetValue(key, out var life)) weather[key] = life = TrailLife(pos, checkRoof: false);
            if (api.World.BlockAccessor.GetRainMapHeightAt(pos) > pos.Y + 1) life = ScentModel.DefaultTrailLifeGameHours;
            var previous = node.WeatherLife > 0 ? node.WeatherLife : node.LifetimeHours;
            if (previous == life) continue;
            var age = now - node.CreatedHours;
            trails[i] = node with { LifetimeHours = age + ScentModel.RemainingLife(node.LifetimeHours - age, previous, life),
                WeatherLife = life };
        }
    }

    private double TrailLife(BlockPos pos, bool checkRoof = true)
    {
        var blocks = api.World.BlockAccessor;
        if (checkRoof && blocks.GetRainMapHeightAt(pos) > pos.Y + 1) return ScentModel.DefaultTrailLifeGameHours;
        var weather = api.ModLoader.GetModSystem<WeatherSystemServer>();
        var precipitation = weather?.GetPrecipitation(pos.X, pos.Y, pos.Z) ?? 0;
        var snow = precipitation > .1 && (blocks.GetClimateAt(pos, EnumGetClimateMode.NowValues)?.Temperature ?? 10) <= 0;
        return ScentModel.TrailLifetimeGameHours(precipitation, snow);
    }

    private bool TryPlayerScent(IServerPlayer player, out double range)
    {
        range = 0;
        var manager = player.InventoryManager;
        if (manager is null) return false;
        var hotbar = manager.GetHotbarInventory();

        var strongest = 0d;
        void Inspect(ItemSlot? slot, double factor)
        {
            if (slot?.Itemstack is not { StackSize: > 0, Collectible: { } item } stack) return;
            strongest = Math.Max(strongest, FoodRange(stack, factor));
            // Equipped bags expose real ItemSlotBagContent slots, handled separately.
            if (item.GetCollectibleInterface<IHeldBag>() is { } bag && !bag.IsEmpty(stack))
                strongest = Math.Max(strongest, NestedRange(bag.GetContents(stack, api.World), slot));
            else if (item is BlockContainer container && !stack.Attributes.HasAttribute("recipeCode"))
                strongest = Math.Max(strongest, NestedRange(container.GetContents(api.World, stack), slot));
        }
        if (hotbar != null) foreach (var slot in hotbar) Inspect(slot, 1);
        Inspect(manager.OffhandHotbarSlot, 1);
        Inspect(manager.MouseItemSlot, 1);
        if (manager.GetOwnInventory(GlobalConstants.backpackInvClassName) is { } pack)
        {
            HashSet<int>? protectedBags = null;
            foreach (var slot in pack)
                if (slot is ItemSlotBagContent content && ItemOdorBag.Active(content.Itemstack, api.World.Calendar, content))
                    (protectedBags ??= []).Add(content.BagIndex);
            foreach (var slot in pack)
            {
                if (slot is not ItemSlotBagContent && slot?.Itemstack?.Collectible.GetCollectibleInterface<IHeldBag>() != null) continue;
                var reduced = slot is ItemSlotBagContent inner && protectedBags?.Contains(inner.BagIndex) == true;
                Inspect(slot, .7 * (reduced ? AbsorberRangeFactor : 1));
            }
        }
        if (manager.GetOwnInventory(GlobalConstants.characterInvClassName) is { } clothes)
            foreach (var slot in clothes) Inspect(slot, .7);
        range = strongest;
        return range > 0;
    }

    internal static double FoodRange(ItemStack? stack, double factor, double absorber = 1)
        => stack is { StackSize: > 0 } && TryClassify(stack, out var kind)
            && kind is not (ScentKind.Rot or ScentKind.Compost)
            ? ScentModel.EffectiveRange(kind, factor, absorber, 1, QuantityFactor(stack)) : 0;

    internal double NestedRange(ItemStack[]? contents, ItemSlot? owner)
    {
        if (contents == null) return 0;
        double strongest = 0, absorber = 1;
        foreach (var stack in contents)
        {
            if (ItemOdorBag.Active(stack, api.World.Calendar, owner)) absorber = AbsorberRangeFactor;
            strongest = Math.Max(strongest, FoodRange(stack, .2));
        }
        return strongest * absorber;
    }

    // Index concrete portion masses once. FoodCatalog.Find also resolves recipes and
    // wildcards, which is too costly to repeat for every slot in every scent sample.
    private readonly Dictionary<AssetLocation, double> portionsByCode = [];
    internal void IndexPortions(FoodCatalog foods)
    {
        foreach (var profile in foods.Foods)
            if (profile.PortionG > 0)
                foreach (var code in profile.Codes)
                    if (!code.Contains('*')) portionsByCode.TryAdd(new AssetLocation(code), profile.PortionG / 250);
    }

    internal static double PortionMass(ItemStack stack)
    {
        var attrs = stack.Attributes;
        var unit = current?.portionsByCode.GetValueOrDefault(stack.Collectible.Code, 1) ?? 1;
        var mass = attrs.GetDecimal("weight", attrs.GetDecimal("weightKg", -1) * 4);
        if (mass <= 0) mass = stack.Collectible.Attributes?["weight"].AsDouble(unit) ?? unit;
        return double.IsFinite(mass) && mass > 0 ? mass : 1;
    }

    private static double QuantityFactor(ItemStack stack)
    {
        var mass = PortionMass(stack);
        var attrs = stack.Attributes;
        var heat = attrs.GetTreeAttribute("temperature")?.GetDecimal("temperature", 20) ?? attrs.GetDecimal("temperature", 20);
        var decay = stack.Collectible.Code.Path.EndsWith("-rotten") ? 1 : ScentCondition.Decay(stack);
        var factor = ScentModel.QuantityFactor(stack.StackSize, mass, decay, heat);
        if (TryClassify(stack, out var kind) && kind == ScentKind.Carcass)
        {
            var remaining = attrs.GetFloat("vsslssmodCarcassRemaining", attrs.GetFloat("animalWeight", 1));
            factor *= Math.Clamp(remaining, .05, 1);
        }
        return factor;
    }

    internal bool HasScent(IServerPlayer player) => carriers.Contains(player.PlayerUID);

    internal bool HasNearbyBait(IServerPlayer player) => player.Entity is { } entity
        && localSources.Any(source => source.Kind is SourceKind.Bait or SourceKind.Trap or SourceKind.GroundCarcass
            && source.Dimension == entity.Pos.Dimension && source.DistanceSquared(entity.Pos) <= 9);

    private static readonly string[] Preserved = ["cooked", "roasted", "smoked", "cured", "dried", "jerky",
        "sausage", "stew", "pie", "bread", "pickled", "salted", "brined", "boiled", "baked", "fried", "vintage", "grilled"];

    internal static bool TryClassify(ItemStack stack, out ScentKind kind)
    {
        kind = default;
        if (stack.Collectible?.Code is null) return false;
        if (!classifications.TryGetValue(stack.Collectible, out var cached))
        {
            cached = new Classification(Classify(stack, out var result) ? result : null);
            classifications.AddOrUpdate(stack.Collectible, cached);
        }
        if (cached.Kind is not { } value) return false;
        kind = value;
        return true;
    }

    private sealed record Classification(ScentKind? Kind);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CollectibleObject, Classification> classifications = new();

    private static bool Classify(ItemStack stack, out ScentKind kind)
    {
        kind = default;
        var code = stack.Collectible.Code;
        var path = code.Path;
        if (OrganicPollutionSource.IsRot(stack)) { kind = ScentKind.Rot; return true; }
        if (path is "compost" or "compostportion") { kind = ScentKind.Compost; return true; }
        if (path.StartsWith("creature-") || path.StartsWith("clothes-") || path.StartsWith("rotten")
            || Preserved.Any(token => path.Contains(token, StringComparison.Ordinal))) return false;
        var head = path.Split('-')[0];
        if (code.Domain == "butchering" && head.StartsWith("dead") || head.Contains("carcass")) kind = ScentKind.Carcass;
        else if (head is "offal" or "guts" or "entrails" or "intestines" or "liver" or "heart" or "kidney") kind = ScentKind.Offal;
        else if (head.Contains("marrow")) kind = ScentKind.Marrow;
        else if (head is "blood" or "bloodportion" or "animalblood" or "bloodmealportion") kind = ScentKind.Blood;
        else if (head is "fish" or "fisheggs" or "fishfillet" or "rawfish" or "fishmeat" or "fillet"
            || head.EndsWith("fish") && (path.Contains("raw") || code.Domain == "primitivesurvival")) kind = ScentKind.RawFish;
        else if (head.EndsWith("meat") || head is "poultry" or "game" or "meatslab" && path.Contains("raw")) kind = ScentKind.RawMeat;
        else return false;
        return true;
    }

    private void InstallSourceHooks()
    {
        harmony = new(PatchId);
        void Observe(Type? type, string name, Type[] parameters, string callback)
        {
            if (type is null) return;
            try
            {
                var method = AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.Name, name);
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(ScentCoordinator), callback));
            }
            catch (Exception ex) { api.Logger.Warning("[vsslssmod] Scent hook {0}.{1} unavailable: {2}", type.Name, name, ex.Message); }
        }
        if (AccessTools.DeclaredMethod(typeof(AiTaskMeleeAttack), "attackTarget", Type.EmptyTypes) is { } attack)
            harmony.Patch(attack, prefix: new HarmonyMethod(typeof(ScentCoordinator), nameof(BeforeNativeBite)));
        Observe(typeof(BlockEntity), nameof(BlockEntity.Initialize), [typeof(ICoreAPI)], nameof(ObserveBlock));
        Observe(typeof(BlockEntity), nameof(BlockEntity.MarkDirty), [typeof(bool), typeof(IPlayer)], nameof(ObserveBlock));
        Observe(typeof(EntityAgent), nameof(EntityAgent.ReceiveDamage), [typeof(DamageSource), typeof(float)], nameof(PigHurt));
        Observe(typeof(EntityAgent), nameof(EntityAgent.ReceiveDamage), [typeof(DamageSource), typeof(float)], nameof(WildlifeHurt));
        Observe(typeof(EntityAgent), nameof(EntityAgent.GetWalkSpeedMultiplier), [typeof(double)], nameof(WildlifeWalkSpeed));
        Observe(typeof(Entity), nameof(Entity.Die), [typeof(EnumDespawnReason), typeof(DamageSource)], nameof(EntityDied));
        Observe(typeof(BlockEntityFirepit), "igniteWithFuel", [typeof(IItemStack)], nameof(Ignited));
        Observe(typeof(BlockEntityFirepit), nameof(BlockEntityFirepit.ToTreeAttributes), [typeof(ITreeAttribute)], nameof(WriteFuel));
        Observe(typeof(BlockEntityFirepit), nameof(BlockEntityFirepit.FromTreeAttributes),
            [typeof(ITreeAttribute), typeof(IWorldAccessor)], nameof(ReadFuel));
        var tracker = AccessTools.TypeByName("Downed.BloodDecalTracker");
        Observe(tracker, "Record", [typeof(IBlockAccessor), typeof(BlockPos), typeof(double)], nameof(DecalPlaced));
        Observe(tracker, "RecordMany", [typeof(IBlockAccessor), typeof(List<BlockPos>), typeof(double)], nameof(DecalsPlaced));
        Observe(tracker, "ClearBloodDecorsAt", [typeof(IBlockAccessor), typeof(BlockPos)], nameof(DecalRemoved));
        foreach (var station in new[] { "Hook", "Table" })
            Observe(AccessTools.TypeByName("Butchering.src.common.blockentity.BlockEntityButcher" + station),
                "processItem", [typeof(IPlayer), typeof(int)], nameof(Butchered));
    }

    private static void Ignited(BlockEntityFirepit __instance, IItemStack __0)
    {
        if (__instance.Api?.Side == EnumAppSide.Server && __instance.IsBurning)
            Fuels.AddOrUpdate(__instance, new(ScentModel.FuelRepellentMultiplier(__0?.Collectible?.Code?.Path)));
    }

    internal static void WriteFuel(BlockEntityFirepit __instance, ITreeAttribute __0)
    {
        if (__instance.IsBurning && Fuels.TryGetValue(__instance, out var fuel)) __0.SetDouble(FuelKey, fuel.Strength);
    }

    internal static void ReadFuel(BlockEntityFirepit __instance, ITreeAttribute __0)
    {
        var strength = __0.GetDouble(FuelKey);
        if (__instance.IsBurning && strength is .7 or 1 or 1.3 or 1.4) Fuels.AddOrUpdate(__instance, new(strength));
        else Fuels.Remove(__instance);
    }

    private static void EntityDied(Entity __instance, EnumDespawnReason __0, DamageSource? __1)
    {
        if (__0 == EnumDespawnReason.Death && __instance.World?.Side == EnumAppSide.Server
            && Biological(__instance) && __1?.GetCauseEntity() is EntityPlayer killer)
            Current?.RecordBlood(__instance.Pos.AsBlockPos, killer.PlayerUID);
    }

    // Transient only. A burst must expire even when the animal leaves the ecology
    // sample (e.g. enters water), and must not be saved as its normal speed.
    private sealed record Burst(long Start, double Peak);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EntityAgent, Burst> bursts = new();

    private void StartBurst(EntityAgent animal)
    {
        var now = api.World.ElapsedMilliseconds;
        if (bursts.TryGetValue(animal, out var prior) && now - prior.Start < 15000) return;
        bursts.AddOrUpdate(animal, new(now, 1.1 * ScentModel.AgeMobility(animal.Code.Path)));
    }

    internal static double BurstSpeed(double normal, double peak, long elapsedMs)
        => normal + Math.Max(0, peak - normal) * Math.Clamp((5000 - elapsedMs) / 2000d, 0, 1);

    private static void WildlifeWalkSpeed(EntityAgent __instance, ref double __result)
    {
        if (__instance is EntityPlayer || __instance.World?.Side != EnumAppSide.Server) return;
        var factor = __instance.WatchedAttributes.GetFloat("vsslssmodWildlifeSpeedFactor", 1);
        double speed = float.IsFinite(factor) ? Math.Clamp(factor, .25f, 1f) : 1;
        if (Current is { } server && server.bursts.TryGetValue(__instance, out var burst))
            speed = BurstSpeed(speed, burst.Peak, __instance.World.ElapsedMilliseconds - burst.Start);
        __result *= speed;
    }

    private static void Butchered(BlockEntity __instance, IPlayer __0, bool __result)
    {
        if (__result && __instance.Api?.Side == EnumAppSide.Server)
            Current?.RecordBlood(__instance.Pos, __0.PlayerUID);
    }

    private static void DecalPlaced(IBlockAccessor __0, BlockPos __1)
    {
        if (Current is { } server && ReferenceEquals(__0, server.api.World.BlockAccessor))
            server.RecordBlood(__1, "downed");
    }

    private static void DecalsPlaced(IBlockAccessor __0, List<BlockPos> __1)
    {
        if (Current is not { } server || !ReferenceEquals(__0, server.api.World.BlockAccessor)) return;
        foreach (var pos in __1.Distinct().Take(32)) server.RecordBlood(pos, "downed");
    }

    private static void DecalRemoved(IBlockAccessor __0, BlockPos __1, int __result)
    {
        if (__result > 0 && Current is { } server && ReferenceEquals(__0, server.api.World.BlockAccessor))
            server.WashBlood(__1);
    }

    internal void WashBlood(BlockPos pos)
    {
        trails.RemoveAll(n => n.BloodSite && n.Dimension == pos.dimension
            && Math.Floor(n.X) == pos.X && Math.Floor(n.Z) == pos.Z
            && (Math.Floor(n.Y) == pos.Y || n.PlayerUid != "downed" && Math.Floor(n.Y) == pos.Y + 1));
    }

    internal void RecordBlood(BlockPos pos, string uid)
    {
        if (string.IsNullOrEmpty(uid)) return;
        trails.RemoveAll(n => n.BloodSite && n.Dimension == pos.dimension
            && Math.Floor(n.X) == pos.X && Math.Floor(n.Y) == pos.Y && Math.Floor(n.Z) == pos.Z);
        trails.Add(new(uid, pos.X + .5, pos.Y + .5, pos.Z + .5, pos.dimension,
            api.World.Calendar.TotalHours, ScentModel.DefaultTrailLifeGameHours, 30, true));
        if (trails.Count > MaximumSavedNodes) trails.RemoveRange(0, trails.Count - MaximumSavedNodes);
    }

    private static ScentCoordinator? current;
    private static ScentCoordinator? Current => current;

    private void Load()
    {
        try
        {
            var bytes = api.WorldManager.SaveGame.GetData(SaveKey);
            if (bytes is null) return;
            if (bytes.Length is 0 or > 2_000_000) throw new InvalidDataException("Invalid scent save size.");
            var envelope = JsonSerializer.Deserialize<SaveEnvelope>(bytes);
            if (envelope is not { Format: "seraph.release.scent", Schema: 1 or 2, Nodes: not null }
                || envelope.Nodes.Count > MaximumSavedNodes
                || envelope.Nodes.Any(n => n is null || string.IsNullOrWhiteSpace(n.PlayerUid) || !double.IsFinite(n.X)
                    || !double.IsFinite(n.Y) || !double.IsFinite(n.Z) || !double.IsFinite(n.CreatedHours)
                    || !double.IsFinite(n.LifetimeHours) || n.LifetimeHours is <= 0 or > 24 || !double.IsFinite(n.Range) || n.Range is < 0 or > 120
                    || !double.IsFinite(n.WeatherLife) || n.WeatherLife is < 0 or > 6
                    || n.Dimension is < -128 or > 128))
                throw new InvalidDataException("Unsupported or invalid scent data.");
            // The calendar may be unavailable during startup. Expire nodes on the first world tick.
            foreach (var node in envelope.Nodes)
                trails.Add(envelope.Schema == 1 ? node with { BloodSite = node.Range == 30 } : node);
        }
        catch (Exception ex)
        {
            saveRejected = true;
            api.Logger.Warning("[vsslssmod] Scent trails were not loaded, and the original save data will be preserved. {0}", ex.Message);
        }
    }

    internal void Save()
    {
        if (saveRejected || api.World.Calendar is null) return;
        try
        {
            var now = api.World.Calendar.TotalHours;
            var envelope = new SaveEnvelope("seraph.release.scent", 2,
                trails.Where(n => n.CreatedHours + n.LifetimeHours > now).TakeLast(MaximumSavedNodes).ToList());
            api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(envelope));
        }
        catch (Exception ex) { api.Logger.Error("[vsslssmod] Scent trail save failed. {0}", ex); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Save();
        api.Event.UnregisterGameTickListener(listener);
        api.Event.UnregisterGameTickListener(motionListener);
        harmony?.UnpatchAll(PatchId);
        if (ReferenceEquals(current, this)) current = null;
        UntrackSources();
        ReleaseMoves();
        trails.Clear(); lastNode.Clear(); animalCooldowns.Clear(); sources.Clear();
    }
}
