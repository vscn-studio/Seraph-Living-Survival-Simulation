using Seraph.Core.Framework;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    internal enum SourceKind { Carrier, Trail, Blood, Carcass, GroundCarcass, PlayerCorpse, Bait, Waste, Fire, Chemical, Stored, Trap, Search, Downed, LivePredator, LivePrey,
        HeldTorch, GroundTorch, Weapon, Heat, Smoke }
    internal readonly record struct Source(double X, double Y, double Z, int Dimension, SourceKind Kind,
        double Range, double Created = 0, string? Owner = null, long ItemId = 0, int Slot = -1, double Expires = 0)
    {
        internal double DistanceSquared(EntityPos pos)
        {
            var dx = X - pos.X;
            var dy = Y - pos.Y;
            var dz = Z - pos.Z;
            return dx * dx + dy * dy + dz * dz;
        }
    }

    private readonly List<Source> sources = [];
    private readonly List<Source> localSources = [];
    private readonly List<EntityAgent> animals = [], animalsForHunt = [];
    private readonly Dictionary<long, (string Owner, double Created)> visited = [];
    private double nextWarning;

    internal static bool Biological(Entity entity) => entity is EntityAgent and not EntityPlayer && entity.Code is { } code
        && !OrganicPollutionSource.IsFantasy(code) && !OrganicPollutionSource.IsPlayerCorpse(code)
        && !code.Path.StartsWith("trader", StringComparison.Ordinal) && !code.Path.StartsWith("villager", StringComparison.Ordinal);

    internal static bool DeadPlayerCorpse(Entity entity) => entity.Code is { Domain: "dead", Path: "playercorpse" }
        || entity.GetType().FullName == "Dead.Entities.EntityPlayerCorpse";

    private readonly Dictionary<string, long> playerSources = new(StringComparer.Ordinal);
    private readonly List<EntityPos> playerPositions = [];
    private readonly SlowCallbackProbe sampleProbe = new("server.wildlife.sample", 80);
    private readonly SlowCallbackProbe ecologyProbe = new("server.wildlife.ecology", 40);
    private readonly SlowCallbackProbe decisionProbe = new("server.wildlife.decisions", 40);
    private readonly Dictionary<string, FoodChainRole> roles = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Hunter, string Prey), bool> diets = [];

    private FoodChainRole RoleOf(string path)
    {
        if (!roles.TryGetValue(path, out var role)) roles[path] = role = ScentModel.FoodRole(path);
        return role;
    }

    private bool Hunts(string? hunter, string? prey)
    {
        if (hunter == null || prey == null) return false;
        var key = (hunter, prey);
        if (!diets.TryGetValue(key, out var result)) diets[key] = result = ScentModel.CanHunt(hunter, prey);
        return result;
    }

    private void SampleWorld(double seconds)
    {
        using var sampling = sampleProbe.Measure(api);
        portions.Clear();
        playerPositions.Clear();
        playerSources.Clear();
        foreach (var player in api.World.AllOnlinePlayers)
            if (player.WorldData?.CurrentGameMode == EnumGameMode.Survival && player.Entity is { Alive: true } living)
            {
                playerPositions.Add(living.Pos);
                playerSources[player.PlayerUID] = living.EntityId;
            }
        SampleFalls(seconds);
        foreach (var n in trails)
            sources.Add(new(n.X, n.Y, n.Z, n.Dimension, n.BloodSite ? SourceKind.Blood : SourceKind.Trail,
                n.Range > 0 ? n.Range : ScentModel.RawMeatRange, n.CreatedHours, n.PlayerUid, n.BloodSite ? 0 : playerSources.GetValueOrDefault(n.PlayerUid), Expires: n.CreatedHours + n.LifetimeHours));

        RefreshBlocks();
        animalsForHunt.Clear();
        var hasLivePrey = tracked.Values.OfType<EntityAgent>().Any(candidate => candidate.Alive && candidate.Code is not null
            && (RoleOf(candidate.Code.Path) & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) != 0);
        foreach (var entity in tracked.Values)
        {
            if (entity.ShouldDespawn || entity.WatchedAttributes.GetBool("vsslssmodCarried")) continue;
            // BloodTrail and the player bleeding bridge publish this same synchronized flag.
            if (entity is EntityAgent { Alive: true } && (entity.WatchedAttributes.GetBool("isBleeding")
                || entity is EntityPlayer && serverHasBleeding(entity))
                && (entity is EntityPlayer { Player.WorldData.CurrentGameMode: EnumGameMode.Survival } || Biological(entity)))
                sources.Add(new(entity.Pos.X, entity.Pos.Y, entity.Pos.Z, entity.Pos.Dimension, SourceKind.Blood, 30,
                    Owner: (entity as EntityPlayer)?.PlayerUID, ItemId: entity.EntityId));
            if (DeadPlayerCorpse(entity))
            {
                if (!AvailableCorpse(entity)) continue;
                var remaining = entity.WatchedAttributes.GetFloat(CarcassRemainingKey, 1);
                if (!float.IsFinite(remaining) || remaining <= 0) continue;
                sources.Add(new(entity.Pos.X, entity.Pos.Y, entity.Pos.Z, entity.Pos.Dimension, SourceKind.PlayerCorpse,
                    48 * Math.Clamp(remaining, CarcassMinimumWeight, 1), ItemId: entity.EntityId));
                continue;
            }
            if (entity is EntityItem { Alive: true, OnGround: true, Itemstack: { StackSize: > 0 } stack } item)
            {
                if (TryClassify(stack, out var kind)) sources.Add(new(item.Pos.X, item.Pos.Y, item.Pos.Z, item.Pos.Dimension,
                    GroundKind(kind), ScentModel.BaseRange(kind) * QuantityFactor(stack), ItemId: item.EntityId));
                continue;
            }
            if (entity is not EntityAgent animal || animal is EntityPlayer || animal.Code is null) continue;
            if (!animal.Alive)
            {
                if (Biological(animal) && !animal.WatchedAttributes.GetBool("vsslssmodCarcassConsumed"))
                {
                    var harvest = animal.GetBehavior<EntityBehaviorHarvestable>();
                    var weight = harvest?.AnimalWeight ?? 1;
                    var bodyMass = Math.Max(.1, (animal.Properties?.Weight ?? 0) / 50d);
                    sources.Add(At(animal, SourceKind.Carcass) with
                    { Range = 60 * ScentModel.QuantityFactor(1, bodyMass) * Math.Clamp(weight, .05, 1) });
                }
                continue;
            }
            // Late-loaded entities may acquire a task manager after OnEntityLoaded.
            if (PigDefence.Supported(animal))
            {
                if (!pigManagers.TryGetValue(animal.EntityId, out var guard)
                    || guard.Manager != animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager)
                    WatchPig(animal);
                if (pigManagers.TryGetValue(animal.EntityId, out guard)) guard.Tick(playerPositions);
            }
            if (animal.State != EnumEntityState.Active || animal.MountedOn != null || animal.Swimming
                || animal.WatchedAttributes.GetInt("generation") > 0 || animal.WatchedAttributes.GetBool("tamed")
                || !string.IsNullOrEmpty(animal.WatchedAttributes.GetString("ownerUid"))) continue;
            WatchStride(animal, seconds);
            var role = RoleOf(animal.Code.Path);
            if (hasLivePrey && (role & (FoodChainRole.Predator | FoodChainRole.Omnivore)) != 0)
                sources.Add(new(animal.Pos.X, animal.Pos.Y, animal.Pos.Z, animal.Pos.Dimension,
                    SourceKind.LivePredator, 20, Owner: animal.Code.Path, ItemId: animal.EntityId));
            if ((role & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) != 0)
            {
                animalsForHunt.Add(animal);
                sources.Add(new(animal.Pos.X, animal.Pos.Y, animal.Pos.Z, animal.Pos.Dimension,
                    SourceKind.LivePrey, 18, Owner: animal.Code.Path, ItemId: animal.EntityId));
            }
            var profile = ProfileFor(animal);
            if (profile.Response == ScentResponse.Ignore) continue;
            if (profile.Scavenger && animal.Code.Domain == "game" && !animal.Code.Path.StartsWith("pig-", StringComparison.Ordinal))
                WatchMeals(animal);
            animals.Add(animal);
        }
        using (ecologyProbe.Measure(api))
        {
            RefreshHuntLimits(seconds);
            UpdateEcology(seconds);
        }
        localSources.Clear();
        foreach (var s in sources)
            if (s.Kind is SourceKind.Fire or SourceKind.Chemical or SourceKind.Bait or SourceKind.Trap or SourceKind.GroundCarcass)
                localSources.Add(s);
        using (decisionProbe.Measure(api)) ProcessAnimals(seconds);
        PublishDebug(seconds);
        foreach (var pair in animalCooldowns.Where(p => seconds - p.Value > 60).ToArray())
            animalCooldowns.Remove(pair.Key);
        if (visited.Count > 0)
        {
            var oldest = api.World.Calendar.TotalHours - 6;
            foreach (var pair in visited.Where(p => p.Value.Created <= oldest || !api.World.LoadedEntities.ContainsKey(p.Key)).ToArray())
                visited.Remove(pair.Key);
        }
    }

    private bool serverHasBleeding(Entity entity)
        => api.ModLoader.GetModSystem<SeraphModSystem>()?.Server?.HasClinicalBleeding(entity) == true;

    private static bool IsScavenger(string path) => path.Split('-')[0] is "hyena" or "fox" or "raccoon"
        or "badger" or "boar" or "pig" or "vulture" or "crow" or "raven" or "eagle" or "gull" or "owl"
        or "bear" or "wolf";

    internal static double DetectionRadius(Source source, EntityPos pos, ScentResponse response,
        double wx, double wz, double appetite, double courage)
    {
        var radius = source.Range * ScentModel.WindMultiplier(pos.X - source.X, pos.Z - source.Z, wx, wz);
        if (source.Kind == SourceKind.Fire)
        {
            // Radiant heat has a short isotropic core. Smoke adds a wind-shaped outer zone.
            var caution = response switch {
                ScentResponse.Avoid => 1, ScentResponse.Curious => .82,
                ScentResponse.Aggressive => .68 - .22 * appetite, _ => 0 };
            if (caution == 0) return 0;
            radius = Math.Max(2.5, radius * caution * (1.2 - .4 * courage));
        }
        else if (response != ScentResponse.Avoid)
        {
            radius *= .35 + .65 * appetite;
            if (source.Kind == SourceKind.LivePrey) radius = Math.Max(radius, 8);
            if (response == ScentResponse.Curious && source.Kind == SourceKind.Carrier) radius *= .5 + .25 * courage;
        }
        return radius;
    }

    internal static double Rank(Source source, EntityPos pos, ScentResponse response, bool scavenger, double wx, double wz,
        double appetite = 1, double courage = .5, bool liveHunter = false)
    {
        var distance = source.DistanceSquared(pos);
        // Timid prey can react up to 20% beyond the ordinary downwind limit.
        if (source.Dimension != pos.Dimension || source.Kind != SourceKind.Fire && distance > source.Range * source.Range * 2.25)
            return double.NegativeInfinity;
        var radius = DetectionRadius(source, pos, response, wx, wz, appetite, courage);
        if (radius <= 0 || distance > radius * radius) return double.NegativeInfinity;
        // Omnivores and raptors keep a curious response to humans, but still
        // need to rank live prey that their diet explicitly permits.
        var hunter = response == ScentResponse.Aggressive || liveHunter;
        if (appetite <= Full && response != ScentResponse.Avoid
            && source.Kind is not (SourceKind.Fire or SourceKind.Blood or SourceKind.LivePrey))
            return double.NegativeInfinity;
        var priority = source.Kind switch
        {
            SourceKind.Fire => 6,
            SourceKind.Downed when hunter => 4,
            SourceKind.Carcass or SourceKind.GroundCarcass when response == ScentResponse.Avoid => 5,
            SourceKind.PlayerCorpse when hunter || scavenger => 5,
            SourceKind.Carrier when hunter => 3,
            SourceKind.Carrier when response == ScentResponse.Curious => 1,
            SourceKind.Stored when response == ScentResponse.Curious => 0,
            SourceKind.Trap or SourceKind.Stored or SourceKind.Bait or SourceKind.Carcass or SourceKind.GroundCarcass when hunter || scavenger => 3,
            SourceKind.Blood when hunter => 5,
            SourceKind.Waste when scavenger => 2,
            SourceKind.Trail when hunter => 2,
            SourceKind.LivePrey when hunter && source.ItemId != 0 => distance <= 36 ? 6 : 3,
            SourceKind.LivePredator when response == ScentResponse.Avoid => 7,
            _ => 0
        };
        return priority == 0 ? double.NegativeInfinity : priority + Math.Min(1, radius / 90) - 1.6 * Math.Sqrt(distance) / radius;
    }

    private static SourceKind GroundKind(ScentKind kind) => kind switch
    {
        ScentKind.Rot or ScentKind.Compost => SourceKind.Waste,
        ScentKind.Carcass => SourceKind.GroundCarcass,
        _ => SourceKind.Bait
    };

    internal static bool IsBaitedTrap(BlockEntity? block)
        => block is BlockEntityContainer { Inventory.Count: > 0 } trap
            && block.GetType().FullName is "PrimitiveSurvival.ModSystem.BESnare" or "PrimitiveSurvival.ModSystem.BEDeadfall"
            && block.Block?.Code?.Domain == "primitivesurvival" && block.Block.Code.Path.Contains("-set-")
            && FoodRange(trap.Inventory[0].Itemstack, 1) > 0;

    internal void SampleBlock(BlockEntity block)
    {
        void Add(SourceKind kind, double range, int slot = -1) => sources.Add(new(block.Pos.X + .5, block.Pos.Y + .5,
            block.Pos.Z + .5, block.Pos.dimension, kind, range, Slot: slot));
        if (block is BlockEntityFirepit fire)
        {
            if (fire.IsBurning) Add(SourceKind.Fire, 12 * (Fuels.TryGetValue(fire, out var fuel)
                ? fuel.Strength : ScentModel.FuelRepellentMultiplier(fire.fuelStack?.Collectible?.Code?.Path)));
            return;
        }
        if (OrganicPollutionSource.TryCompost(block, api.World, out _, out _)) Add(SourceKind.Waste, 15);
        if (block is not BlockEntityContainer container || container.Inventory is null) return;
        if (block.GetType().FullName is "PrimitiveSurvival.ModSystem.BESnare" or "PrimitiveSurvival.ModSystem.BEDeadfall")
        {
            if (IsBaitedTrap(block)) Add(SourceKind.Trap, FoodRange(container.Inventory[0].Itemstack, 1));
            return;
        }
        var containment = OrganicPollutionSource.Containment(container);
        if (containment == WasteContainment.SealedWatertight) return;
        if ((containment == WasteContainment.OpenWatertight || block.GetType().Name.Contains("Vat", StringComparison.OrdinalIgnoreCase))
            && OrganicPollutionSource.ChemicalContents(container) is { } contents)
            Add(SourceKind.Chemical, contents.Kind == OrganicWasteKind.Tanning ? 1 : .4);
        // Collapse ordinary storage to its strongest emission to avoid redundant
        // wall checks on dozens of stacks at exactly the same position.
        var stored = 0d;
        var absorber = 1d;
        if (containment != WasteContainment.Exposed)
            foreach (var slot in container.Inventory)
                if (slot?.Itemstack?.Collectible is ItemOdorBag && ItemOdorBag.Active(slot.Itemstack, api.World.Calendar, slot))
                    absorber = AbsorberRangeFactor;
        for (int index = 0; index < container.Inventory.Count; index++)
        {
            var slot = container.Inventory[index];
            if (slot?.Itemstack is not { StackSize: > 0 } stack) continue;
            if (stack.Collectible?.GetCollectibleInterface<IHeldBag>() is { } bag && !bag.IsEmpty(stack))
            {
                var nested = NestedRange(bag.GetContents(stack, api.World), slot);
                if (nested > 0) Add(SourceKind.Stored, nested);
            }
            if (!TryClassify(stack, out var kind)) continue;
            var exposed = containment == WasteContainment.Exposed;
            var range = ScentModel.BaseRange(kind) * QuantityFactor(stack) * absorber;
            if (kind is not (ScentKind.Rot or ScentKind.Compost) && !exposed)
                stored = Math.Max(stored, range * .2);
            else Add(kind == ScentKind.Carcass && block is not BlockEntityGroundStorage
                    ? SourceKind.Carcass : GroundKind(kind), range, block is BlockEntityGroundStorage ? index : -1);
        }
        if (stored > 0) Add(SourceKind.Stored, stored);
    }
}
