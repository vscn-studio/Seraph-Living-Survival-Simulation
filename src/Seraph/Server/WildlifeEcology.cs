using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Seraph.Core.Framework;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private sealed class Family
    {
        internal readonly List<EntityAgent> Members = [];
        internal EntityAgent? Leader;
        internal int Young;
        internal double Radius, NextRoute, NextDen;
        internal BlockPos? Den;
        internal string? Kind;
        internal Source? Route;
        internal int Scan;
        internal int Adults => Members.Count - Young;
    }

    private readonly record struct Group(int Dimension, string Species, long Id);
    private readonly Dictionary<Group, Family> families = [];
    private readonly Dictionary<long, (Vec3d Position, double Time)> ecologyPositions = [];
    private readonly Dictionary<long, (string Action, Source Goal)> orders = [];
    private readonly Dictionary<long, long> carried = [];
    private readonly Dictionary<Group, double> conflictCooldowns = [];
    private double nextSupplement;
    private int routeCursor;

    internal static bool Young(string path) => path.Split('-').Any(part =>
        part is "baby" or "juvenile" or "pup" or "cub" or "calf" or "fawn" or "young" or "chick" or "kid" or "lamb");

    private static bool EcologyAnimal(EntityAgent a) => a.Alive && a.MountedOn == null
        && !a.WatchedAttributes.GetBool("tamed")
        && string.IsNullOrEmpty(a.WatchedAttributes.GetString("ownerUid"));

    private static bool AnimalBleeding(EntityAgent a) => a.WatchedAttributes.GetBool("isBleeding")
        || a.WatchedAttributes.GetBool("bleeding") || a.WatchedAttributes.GetBool("Bleeding");

    private static Group FamilyKey(EntityAgent a) => new(a.Pos.Dimension, a.Code.Domain + ":" + SpeciesKey(a.Code.Path),
        a.HerdId > 0 ? a.HerdId : -a.EntityId);

    private void UpdateEcology(double seconds)
    {
        orders.Clear();
        foreach (var f in families.Values) { f.Members.Clear(); f.Leader = null; f.Young = 0; }
        foreach (var a in animals)
        {
            if (!Biological(a) || !EcologyAnimal(a)) continue;
            UpdateFatigue(a, seconds);
            var seasonal = Seasonal(a.Code.Path);
            var species = a.Code.Domain + ":" + SpeciesKey(a.Code.Path);
            if (!seasonal && !DenSpecies(species) && a.HerdId <= 0) continue;
            var key = FamilyKey(a);
            if (!families.TryGetValue(key, out var f)) families[key] = f = new();
            f.Members.Add(a);
            if (Young(a.Code.Path)) f.Young++;
            else if (f.Leader == null || a.EntityId < f.Leader.EntityId) f.Leader = a;
        }
        var denBudget = 2;
        var budget = 5;
        var active = families.Keys.ToArray();
        for (int i = 0; i < active.Length; i++)
        {
            var key = active[(routeCursor + i) % active.Length];
            var f = families[key];
            if (f.Members.Count == 0) { families.Remove(key); continue; }
            f.Radius = TerritoryRadius(f.Adults, f.Young);
            if (f.Leader is { } leader && Seasonal(leader.Code.Path) && seconds >= f.NextRoute && budget > 0)
            {
                budget--;
                PlanMigration(f, leader, seconds);
            }
            if (DenSpecies(key.Species) && f.Leader != null && seconds >= f.NextDen && denBudget > 0)
            {
                denBudget--;
                LocateDen(f, seconds);
            }
            foreach (var a in f.Members)
            {
                var attrs = a.WatchedAttributes;
                attrs.SetBool("vsslssmodTerritoryConflict", false);
                var role = a == f.Leader ? "leader" : Young(a.Code.Path) ? "juvenile" : "adult";
                if (attrs.GetString("vsslssmodPackRole") != role) attrs.SetString("vsslssmodPackRole", role);
                if (attrs.GetLong("vsslssmodPackLeader") != (f.Leader?.EntityId ?? 0)) attrs.SetLong("vsslssmodPackLeader", f.Leader?.EntityId ?? 0);
                if (attrs.GetInt("vsslssmodPackMembers") != f.Members.Count) attrs.SetInt("vsslssmodPackMembers", f.Members.Count);
                if (attrs.GetInt("vsslssmodPackYoung") != f.Young) attrs.SetInt("vsslssmodPackYoung", f.Young);
                if (attrs.GetFloat("vsslssmodTerritoryRadius") != f.Radius) attrs.SetFloat("vsslssmodTerritoryRadius", (float)f.Radius);
                if (attrs.GetString("vsslssmodDenKind") != (f.Kind ?? "none")) attrs.SetString("vsslssmodDenKind", f.Kind ?? "none");
                if (f.Den is { } den)
                {
                    attrs.SetInt("vsslssmodDenX", den.X);
                    attrs.SetInt("vsslssmodDenY", den.Y);
                    attrs.SetInt("vsslssmodDenZ", den.Z);
                    attrs.SetInt("vsslssmodDenDimension", den.dimension);
                }
                if (f.Route is { } route && f.Leader != null && route.Dimension == a.Pos.Dimension)
                {
                    if (a != f.Leader && a.Pos.SquareDistanceTo(f.Leader.Pos) > 49)
                        route = At(f.Leader);
                    if (route.DistanceSquared(a.Pos) > 9) orders[a.EntityId] = ("Migrate", route);
                }
            }
        }
        routeCursor = active.Length == 0 ? 0 : (routeCursor + 5) % active.Length;
        UpdateCarriers(seconds);
        ResolveConflicts(seconds);
        PlanPackHunts(seconds);
        SupplementWildlife(seconds);
    }

    private string? Shelter(BlockPos p)
    {
        var b = api.World.BlockAccessor;
        if (b.GetChunkAtBlockPos(p) == null || b.GetBlock(p).Id != 0 || b.GetBlock(p.UpCopy()).Id != 0) return null;
        var floor = b.GetBlock(p.DownCopy());
        if (!floor.SideSolid[BlockFacing.UP.Index] || floor.BlockMaterial is EnumBlockMaterial.Air or EnumBlockMaterial.Water or EnumBlockMaterial.Lava) return null;
        var roofBlock = b.GetBlock(p.UpCopy(2));
        if (roofBlock.Id == 0 || !roofBlock.SideSolid[BlockFacing.DOWN.Index]) return null;
        var wood = roofBlock.BlockMaterial == EnumBlockMaterial.Wood;
        var exits = 0;
        foreach (var side in BlockFacing.HORIZONTALS)
        {
            var adjacent = p.AddCopy(side);
            var wall = b.GetBlock(adjacent);
            if (wall.Id == 0 && b.GetBlock(adjacent.UpCopy()).Id == 0) exits++;
        }
        if (exits == 0 || api.World.Claims?.Get(p)?.Length > 0) return null;
        return wood ? "tree-or-rock-hollow" : "cave";
    }

    private static bool DenSpecies(string species) => species.EndsWith(":wolf", StringComparison.OrdinalIgnoreCase)
        || species.EndsWith(":fox", StringComparison.OrdinalIgnoreCase)
        || species.EndsWith(":bear", StringComparison.OrdinalIgnoreCase)
        || species.EndsWith(":hyena", StringComparison.OrdinalIgnoreCase);
    private static bool ConflictSpecies(string species) => DenSpecies(species)
        || species.EndsWith(":boar", StringComparison.OrdinalIgnoreCase)
        || species.EndsWith(":pig", StringComparison.OrdinalIgnoreCase);

    private void LocateDen(Family f, double seconds)
    {
        var leader = f.Leader!;
        var center = leader.Pos.AsBlockPos;
        var data = leader.Attributes;
        f.NextDen = seconds + 3;
        if (f.Den == null && data.HasAttribute("seraphDenX") && data.GetInt("seraphDenDimension") == center.dimension)
            f.Den = new(data.GetInt("seraphDenX"), data.GetInt("seraphDenY"), data.GetInt("seraphDenZ"), center.dimension);
        bool Available(BlockPos p) => !families.Values.Any(other => other != f && other.Den is { } d
            && d.dimension == p.dimension && Math.Pow(d.X-p.X,2)+Math.Pow(d.Z-p.Z,2) < Math.Pow(f.Radius+other.Radius+8,2));
        if (f.Den is { } saved)
        {
            if (api.World.BlockAccessor.GetChunkAtBlockPos(saved) == null) return;
            if ((f.Kind = Shelter(saved)) != null && Available(saved)) { f.NextDen = seconds + 45; return; }
            f.Den = null;
            f.Kind = null;
            data.RemoveAttribute("seraphDenX");
        }
        // Scan a bounded slice of a permuted 65 x 65 footprint per family.
        for (int n = 0; n < 32; n++)
        {
            var i = f.Scan++ * 67 % 4225;
            var p = center.AddCopy(i % 65 - 32, 0, i / 65 - 32);
            for (int dy = -4; dy <= 4; dy++)
            {
                p.Y = center.Y + dy;
                if (Shelter(p) is not { } kind || !Available(p)) continue;
                f.Den = p;
                f.Kind = kind;
                f.NextDen = seconds + 45;
                data.SetInt("seraphDenX", p.X);
                data.SetInt("seraphDenY", p.Y);
                data.SetInt("seraphDenZ", p.Z);
                data.SetInt("seraphDenDimension", p.dimension);
                return;
            }
        }
    }

    private static Source At(EntityAgent a) => new(a.Pos.X, a.Pos.Y, a.Pos.Z, a.Pos.Dimension,
        SourceKind.Search, 10, ItemId: a.EntityId);

    private static Source At(Entity entity, SourceKind kind = SourceKind.Carcass)
        => new(entity.Pos.X, entity.Pos.Y, entity.Pos.Z, entity.Pos.Dimension, kind, 60, ItemId: entity.EntityId);

    private bool IsWolf(Family f) => f.Leader?.Code?.Path.StartsWith("wolf-", StringComparison.OrdinalIgnoreCase) == true;

    private void UpdateCarriers(double seconds)
    {
        foreach (var pair in carried.ToArray())
        {
            if (tracked.GetValueOrDefault(pair.Key) is not EntityAgent carrier
                || tracked.GetValueOrDefault(pair.Value) is not Entity target
                || !carrier.Alive || target.ShouldDespawn)
            { carried.Remove(pair.Key); continue; }
            target.Pos.SetPos(carrier.Pos.X - Math.Sin(carrier.Pos.Yaw) * 1.15,
                carrier.Pos.InternalY + .35, carrier.Pos.Z - Math.Cos(carrier.Pos.Yaw) * 1.15);
            target.Pos.Yaw = carrier.Pos.Yaw;
            target.PositionBeforeFalling.Set(target.Pos.X, target.Pos.InternalY, target.Pos.Z);
            target.WatchedAttributes.SetLong("vsslssmodCarriedBy", carrier.EntityId);
            var family = families.Values.FirstOrDefault(f => f.Members.Contains(carrier));
            if (family?.Den is not { } den
                || carrier.Pos.SquareDistanceTo(new Vec3d(den.X + .5, den.Y, den.Z + .5)) > 16) continue;
            target.WatchedAttributes.SetBool("vsslssmodCarried", false);
            target.WatchedAttributes.SetInt("vsslssmodDenX", den.X);
            target.WatchedAttributes.SetInt("vsslssmodDenY", den.Y);
            target.WatchedAttributes.SetInt("vsslssmodDenZ", den.Z);
            carried.Remove(carrier.EntityId);
            carrier.WatchedAttributes.SetBool("vsslssmodDenFeeding", true);
        }
        foreach (var family in families.Values)
        {
            if (!IsWolf(family) || family.Leader is not { } leader || family.Den is not { } den) continue;
            var existing = carried.ContainsKey(leader.EntityId);
            if (!existing && leader.Pos.SquareDistanceTo(new Vec3d(den.X + .5, den.Y, den.Z + .5)) < 16)
                FeedDen(family, leader, seconds);
            if (existing) continue;
            var body = tracked.Values.Where(e => (e is EntityAgent { Alive: false } corpse && Biological(corpse)
                    || e is EntityItem { Alive: true, OnGround: true } item && IsCarcassStack(item.Itemstack))
                    && !e.WatchedAttributes.GetBool("vsslssmodCarried")
                    && e.Pos.Dimension == leader.Pos.Dimension && e.Pos.SquareDistanceTo(leader.Pos) < 144
                    && !e.WatchedAttributes.GetBool("vsslssmodCarcassConsumed"))
                .OrderBy(e => e.Pos.SquareDistanceTo(leader.Pos)).FirstOrDefault();
            if (body is null) continue;
            carried[leader.EntityId] = body.EntityId;
            body.WatchedAttributes.SetBool("vsslssmodCarried", true);
            orders[leader.EntityId] = ("Carry", new Source(den.X + .5, den.Y, den.Z + .5, den.dimension, SourceKind.Search, 8));
            PlayEcologyAnimation(leader, "carry");
        }
        foreach (var family in families.Values)
            foreach (var member in family.Members.Where(a => a.WatchedAttributes.GetBool("vsslssmodDenFeeding")))
                if (seconds - member.WatchedAttributes.GetDouble("vsslssmodDenFeedAnimAt") > 5)
                    member.WatchedAttributes.SetBool("vsslssmodDenFeeding", false);
    }

    private void FeedDen(Family family, EntityAgent leader, double seconds)
    {
        var corpse = tracked.Values.Where(e => (e is EntityAgent { Alive: false } || e is EntityItem { Alive: true, OnGround: true })
            && e.WatchedAttributes.GetInt("vsslssmodDenX") == family.Den!.X
            && e.WatchedAttributes.GetInt("vsslssmodDenZ") == family.Den!.Z).OrderByDescending(e => e.EntityId).FirstOrDefault();
        if (corpse is null) return;
        if (!minds.TryGetValue(leader.EntityId, out var mind)) minds[leader.EntityId] = mind = new Mind(leader.EntityId);
        var source = At(corpse, corpse is EntityItem ? SourceKind.GroundCarcass : SourceKind.Carcass);
        if (!(corpse is EntityItem ? TryConsumeCarcassItem(leader, source, mind, seconds) : TryConsumeCarcassBody(leader, source, mind, seconds))) return;
        leader.WatchedAttributes.SetDouble("vsslssmodDenFeedAnimAt", seconds);
        foreach (var pup in family.Members.Where(a => Young(a.Code.Path)))
        {
            pup.WatchedAttributes.SetDouble("vsslssmodLastMealTotalHours", api.World.Calendar.TotalHours);
            pup.WatchedAttributes.SetBool("vsslssmodDenFed", true);
            PlayEcologyAnimation(pup, "eat");
        }
        PlayEcologyAnimation(leader, "eat");
    }

    private static void PlayEcologyAnimation(EntityAgent animal, string requested)
    {
        if (animal.AnimManager is not { } manager) return;
        var available = animal.Properties?.Client?.Animations?.FirstOrDefault(a =>
            string.Equals(a.Code, requested, StringComparison.OrdinalIgnoreCase)
            || requested == "carry" && (a.Code.Equals("Walk", StringComparison.OrdinalIgnoreCase)
                || a.Code.Equals("walk", StringComparison.OrdinalIgnoreCase)));
        if (available is not null) manager.StartAnimation(available.Clone().Init());
    }

    private void PlanPackHunts(double seconds)
    {
        foreach (var family in families.Values.Where(IsWolf))
        {
            if (family.Leader is not { } leader || family.Young > 0 && family.Members.Count < 3
                || carried.ContainsKey(leader.EntityId)) continue;
            if (leader.WatchedAttributes.GetDouble("vsslssmodFatigue") > .72 || Appetite(leader, api.World.Calendar.TotalHours) < .35) continue;
            var prey = tracked.Values.OfType<EntityAgent>().Where(p => p.Alive && p.Code is not null
                    && p.Pos.Dimension == leader.Pos.Dimension && ScentModel.CanHunt(leader.Code.Path, p.Code.Path)
                    && p.Pos.SquareDistanceTo(leader.Pos) < 900)
                .OrderBy(p => p.Pos.SquareDistanceTo(leader.Pos)).FirstOrDefault();
            if (prey is null) continue;
            var target = At(prey, SourceKind.LivePrey);
            leader.WatchedAttributes.SetLong("vsslssmodPackHuntTarget", prey.EntityId);
            leader.WatchedAttributes.SetBool("vsslssmodPackHuntLeader", true);
            var adults = family.Members.Where(a => !Young(a.Code.Path)).ToArray();
            for (var i = 0; i < adults.Length; i++)
            {
                if (orders.ContainsKey(adults[i].EntityId)) continue;
                var angle = Math.PI * 2 * i / Math.Max(1, adults.Length);
                var flank = new Source(prey.Pos.X + Math.Cos(angle) * 2.3, prey.Pos.Y,
                    prey.Pos.Z + Math.Sin(angle) * 2.3, prey.Pos.Dimension, SourceKind.LivePrey, 18,
                    ItemId: prey.EntityId, Owner: prey.Code.Path);
                orders[adults[i].EntityId] = ("PackHunt", flank);
                adults[i].WatchedAttributes.SetLong("vsslssmodPackHuntTarget", prey.EntityId);
                adults[i].WatchedAttributes.SetBool("vsslssmodPackHuntLeader", adults[i] == leader);
                if (adults[i].Pos.SquareDistanceTo(prey.Pos) <= 16) PackAttack(adults[i], prey, seconds);
            }
        }
    }

    private static bool Ready(EntityAgent a, double seconds, string key, double cooldown)
    {
        var last = a.WatchedAttributes.GetDouble(key, double.NegativeInfinity);
        if (seconds - last < cooldown) return false;
        a.WatchedAttributes.SetDouble(key, seconds);
        return true;
    }

    private void PackAttack(EntityAgent hunter, EntityAgent prey, double seconds)
    {
        if (!Ready(hunter, seconds, "vsslssmodLastPackBite", 2.2) || !prey.Alive
            || prey.GetBehavior<Vintagestory.GameContent.EntityBehaviorHealth>() is null) return;
        var damage = Math.Clamp((hunter.Properties?.Weight ?? 30) / 45f, .8f, 3.5f);
        prey.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, Type = EnumDamageType.SlashingAttack,
            SourceEntity = hunter, CauseEntity = hunter, DamageTier = 1, KnockbackStrength = .3f }, damage);
        PlayEcologyAnimation(hunter, "attack-withwindup");
        hunter.World.PlaySoundAt(new AssetLocation("game:sounds/creature/wolf/attack*"), hunter, null, true, 12, .45f);
    }

    private void ResolveConflicts(double seconds)
    {
        var groups = families.Where(a => a.Value.Leader != null).ToArray();
        for (var i = 0; i < groups.Length; i++)
        for (var j = i + 1; j < groups.Length; j++)
        {
            var first = groups[i];
            var second = groups[j];
            var firstLeader = first.Value.Leader;
            var secondLeader = second.Value.Leader;
            if (first.Key.Dimension != second.Key.Dimension || first.Key.Species != second.Key.Species
                || !ConflictSpecies(first.Key.Species)
                || firstLeader is null || secondLeader is null
                || firstLeader.Pos.SquareDistanceTo(secondLeader.Pos)
                    >= Math.Pow((first.Value.Radius + second.Value.Radius) * .65, 2)) continue;
            var a = first.Value; var b = second.Value;
            foreach (var member in a.Members.Concat(b.Members)) member.WatchedAttributes.SetBool("vsslssmodTerritoryConflict", true);
            var strongest = a.Adults > b.Adults ? a : b.Adults > a.Adults ? b
                : (a.Leader!.EntityId & 1) == 0 ? a : b;
            var weaker = strongest == a ? b : a;
            var key = weakestKey(strongest, weaker);
            if (conflictCooldowns.GetValueOrDefault(key) > seconds) continue;
            conflictCooldowns[key] = seconds + 4;
            var leader = strongest.Leader!; var opponent = weaker.Leader!;
            var distance = leader.Pos.SquareDistanceTo(opponent.Pos);
            leader.WatchedAttributes.SetString("vsslssmodConflictDecision", distance < 25 ? "fight" : "challenge");
            opponent.WatchedAttributes.SetString("vsslssmodConflictDecision", weaker.Young > 0 ? "protect-and-yield" : "yield");
            if (distance < 16 && weaker.Young == 0) PackAttack(leader, opponent, seconds);
            else
            {
                var dx = opponent.Pos.X - leader.Pos.X; var dz = opponent.Pos.Z - leader.Pos.Z;
                var length = Math.Max(1, Math.Sqrt(dx * dx + dz * dz));
                var retreat = new Source(opponent.Pos.X + dx / length * (weaker.Radius + 8), opponent.Pos.Y,
                    opponent.Pos.Z + dz / length * (weaker.Radius + 8), opponent.Pos.Dimension, SourceKind.Search, 10);
                foreach (var member in weaker.Members.Where(x => !Young(x.Code.Path))) orders[member.EntityId] = ("Withdraw", retreat);
            }
        }
        static Group weakestKey(Family a, Family b) => new(0, a.Leader?.Code?.Path ?? "", b.Leader?.EntityId ?? 0);
    }

    private void SupplementWildlife(double seconds)
    {
        if (seconds < nextSupplement || api.World.AllOnlinePlayers.Length == 0) return;
        nextSupplement = seconds + 600;
        var source = api.World.AllOnlinePlayers.Where(p => p.WorldData?.CurrentGameMode == EnumGameMode.Survival)
            .Select(p => p.Entity).OfType<EntityAgent>()
            .Where(p => p.Alive && p.Pos.Dimension >= 0).OrderBy(p => p.EntityId % 7).FirstOrDefault();
        if (source is null) return;
        var rng = new Random(unchecked((int)(source.EntityId ^ (long)api.World.Calendar.TotalDays)));
        var preyCount = tracked.Values.OfType<EntityAgent>().Count(a => a.Alive && a.Pos.Dimension == source.Pos.Dimension
            && a.Pos.SquareDistanceTo(source.Pos) < 16384 && (ScentModel.FoodRole(a.Code?.ToString())
                & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) != 0);
        var predatorCount = tracked.Values.OfType<EntityAgent>().Count(a => a.Alive && a.Pos.Dimension == source.Pos.Dimension
            && a.Pos.SquareDistanceTo(source.Pos) < 16384 && ScentModel.FoodRole(a.Code?.ToString()).HasFlag(FoodChainRole.Predator));
        var predatorAttraction = preyCount >= 8 && predatorCount < 2 && rng.NextDouble() < .35;
        var regionalPreyCodes = tracked.Values.OfType<EntityAgent>()
            .Where(a => a.Alive && WildAnimal(a) && a.Code is not null && a.Pos.Dimension == source.Pos.Dimension
                && a.Pos.SquareDistanceTo(source.Pos) < 16384
                && (ScentModel.FoodRole(a.Code.ToString()) & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) != 0)
            .Select(a => a.Code!.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var spawnCodes = predatorAttraction ? new[] { "game:wolf-eurasian-adult-male" }
            : regionalPreyCodes.Concat(new[] { "game:hare-european-baby-male", "game:chicken-hen" })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!predatorAttraction && preyCount >= 12 || predatorAttraction && predatorCount >= 2) return;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var distance = predatorAttraction ? 128 : 72;
            var p = source.Pos.AsBlockPos.AddCopy(rng.Next(-distance, distance + 1), 0, rng.Next(-distance, distance + 1));
            if (!SpawnPointAllowed(p, source)) continue;
            var ddx = p.X - source.Pos.X; var ddz = p.Z - source.Pos.Z;
            var minDistance = predatorAttraction ? 9216 : 4096;
            if (ddx * ddx + ddz * ddz < minDistance || api.World.Claims?.Get(p)?.Length > 0) continue;
            if (api.World.DefaultSpawnPosition is { } spawn)
            {
                var sx = p.X - spawn.X; var sz = p.Z - spawn.Z;
                if (sx * sx + sz * sz < 9216) continue;
            }
            p.Y = api.World.BlockAccessor.GetRainMapHeightAt(p) + 1;
            var floor = api.World.BlockAccessor.GetBlock(p.DownCopy());
            if (api.World.BlockAccessor.GetBlock(p).Id != 0 || floor.IsLiquid() || !floor.SideSolid[BlockFacing.UP.Index]) continue;
            foreach (var code in spawnCodes.OrderBy(_ => rng.Next()))
            {
                var properties = api.World.GetEntityType(new AssetLocation(code));
                if (properties is null) continue;
                var entity = api.ClassRegistry.CreateEntity(properties) as EntityAgent;
                if (entity is null) continue;
                entity.Pos.SetPosWithDimension(new Vec3d(p.X + .5, p.Y, p.Z + .5));
                entity.HerdId = api.World.Rand.Next(1, int.MaxValue);
                entity.Attributes.SetString("origin", "seraph-ecology");
                api.World.SpawnEntity(entity);
                return;
            }
        }
    }

    internal static bool SpawnPointAllowed(BlockPos p, EntityAgent reference)
        => p.dimension == reference.Pos.Dimension && p.Y > 1 && p.Y < 250;

    private void UpdateFatigue(EntityAgent animal, double seconds)
    {
        var old = animal.WatchedAttributes.GetDouble("vsslssmodFatigue");
        if (ecologyPositions.TryGetValue(animal.EntityId, out var last))
        {
            var distance = Math.Sqrt(animal.Pos.XYZ.SquareDistanceTo(last.Position));
            var dt = Math.Clamp(seconds - last.Time, 0, 3);
            var bleeding = AnimalBleeding(animal);
            var health = animal.WatchedAttributes.GetTreeAttribute("health");
            var healthRatio = health?.GetFloat("maxhealth") > 0
                ? Math.Clamp(health.GetFloat("currenthealth") / health.GetFloat("maxhealth"), 0, 1) : 1;
            var age = ScentModel.AgeMobility(animal.Code?.ToString());
            var speed = distance / Math.Max(.25, dt);
            var effort = Math.Clamp(speed / (.035 * age), 0, 1.5);
            var next = Math.Clamp(old + (distance > .02
                ? dt * (.004 + .012 * effort + (bleeding ? .006 : 0) + (1 - healthRatio) * .01)
                : -dt * .02), 0, 1);
            if (old != next) animal.WatchedAttributes.SetDouble("vsslssmodFatigue", next);
            var mobility = Math.Clamp(age * (.55 + .45 * healthRatio) * (bleeding ? .72 : 1) * (1 - .35 * next), .25, 1);
            animal.WatchedAttributes.SetFloat("vsslssmodWildlifeSpeedFactor", (float)mobility);
            if (distance > .5 && distance < 9) Trample(animal);
        }
        else
        {
            animal.WatchedAttributes.SetFloat("vsslssmodWildlifeSpeedFactor",
                (float)Math.Clamp(ScentModel.AgeMobility(animal.Code?.ToString()) * (AnimalBleeding(animal) ? .72 : 1), .25, 1));
        }
        ecologyPositions[animal.EntityId] = (animal.Pos.XYZ, seconds);
    }

    internal static double TerritoryRadius(int adults, int young)
        => Math.Clamp(18 + Math.Max(1, adults) * 6 + Math.Min(young, 4) * 2, 18, 72);

    internal static string SpeciesKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "unknown";
        var parts = path.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? path : parts[0];
    }


    private static bool Seasonal(string path) => SpeciesKey(path) is "deer" or "elk" or "moose"
        or "goose" or "crane" or "reindeer" or "caribou" or "greylag";

    internal static double MigrationPressure(string? path, int month, double temperature)
    {
        if (path == null || !Seasonal(path) || !double.IsFinite(temperature)) return 0;
        if (temperature < -5 || temperature > 27) return 1;
        if (month is 3 or 4 or 10 or 11) return .8;
        if (month is 12 or 1 or 2) return temperature < 5 ? .55 : .3;
        if (month is 6 or 7 or 8) return temperature > 20 ? .25 : .12;
        return temperature < 2 ? .6 : .12;
    }

    internal static double TrailPreference(Block? block)
    {
        if (block?.Code is not { Domain: "desirepaths" } code ||
            !(code.Path.StartsWith("soilpath-") || code.Path.StartsWith("soilpathslab-"))) return 0;
        return Math.Clamp((block.WalkSpeedMultiplier - 1) * 10, 0, 2);
    }

    private void PlanMigration(Family family, EntityAgent leader, double seconds)
    {
        var pos = leader.Pos.AsBlockPos;
        var blocks = api.World.BlockAccessor;
        var calendar = api.World.Calendar;
        family.NextRoute = seconds + 12;
        var yearDays = Math.Max(1, calendar.DaysPerYear);
        var month = Math.Clamp(1 + (int)Math.Floor(calendar.DayOfYear * 12d / yearDays), 1, 12);
        var currentTemp = blocks.GetClimateAt(pos, EnumGetClimateMode.NowValues)?.Temperature ?? 10;
        // Keep a route until the family reaches it. Replanning every sample
        // used to replace the destination before the first path request could
        // complete, which made migration appear stuck at zero progress.
        if (family.Route is { } existing && existing.Dimension == leader.Pos.Dimension
            && existing.DistanceSquared(leader.Pos) > 36)
        {
            foreach (var member in family.Members)
            {
                member.WatchedAttributes.SetFloat("vsslssmodMigrationPressure",
                    (float)MigrationPressure(leader.Code.Path, month, currentTemp));
                member.WatchedAttributes.SetBool("vsslssmodMigrationActive", true);
                member.WatchedAttributes.SetFloat("vsslssmodMigrationDistance",
                    (float)Math.Sqrt(existing.DistanceSquared(member.Pos)));
            }
            return;
        }
        family.Route = null;
        var temp = currentTemp;
        var pressure = MigrationPressure(leader.Code.Path, month, temp);
        // Even a mild seasonal pressure can produce a short relocation. The
        // old .65 gate meant healthy herds never received a route in ordinary
        // seasons, so the debug value stayed nonzero while entities never moved.
        if (pressure >= .10)
        {
            var warming = temp < 9 || month is 3 or 4 or 5 || month is 10 or 11 && temp < 18;
            var south = calendar.GetHemisphere(pos) == EnumHemisphere.South;
            var bearing = warming != south ? 0d : Math.PI;
            var best = double.NegativeInfinity;
            for (var i = -3; i <= 3; i++)
            {
                var angle = bearing + i * .42;
                var p = pos.AddCopy((int)Math.Round(Math.Sin(angle)*24), 0, (int)Math.Round(Math.Cos(angle)*24));
                if (blocks.GetChunkAtBlockPos(p) == null) continue;
                p.Y = blocks.GetRainMapHeightAt(p) + 1;
                if (Math.Abs(p.Y - pos.Y) > 7 || blocks.GetChunkAtBlockPos(p) == null
                    || api.World.Claims.Get(p)?.Length > 0) continue;
                var floor = blocks.GetBlock(p.DownCopy());
                if (floor.IsLiquid() || !floor.SideSolid[BlockFacing.UP.Index] && TrailPreference(floor) == 0
                    || blocks.GetBlock(p).Id != 0 || blocks.GetBlock(p.UpCopy()).Id != 0) continue;
                var t = blocks.GetClimateAt(p, EnumGetClimateMode.NowValues)?.Temperature ?? temp;
                var score = (warming ? t-temp : temp-t) + Math.Cos(angle-bearing)*3
                    + TrailPreference(floor) - Math.Abs(p.Y - pos.Y)*.3;
                if (score <= best) continue;
                best = score;
                family.Route = new(p.X+.5, p.Y, p.Z+.5, p.dimension, SourceKind.Search, 16);
            }
        }
        foreach (var a in family.Members)
        {
            a.WatchedAttributes.SetFloat("vsslssmodMigrationPressure", (float)pressure);
            a.WatchedAttributes.SetBool("vsslssmodMigrationActive", family.Route != null);
            a.WatchedAttributes.SetFloat("vsslssmodMigrationDistance", family.Route is { } route
                ? (float)Math.Sqrt(route.DistanceSquared(a.Pos)) : 0);
        }
    }

    private readonly Dictionary<long, EntityBehavior> pathWalkers = [];
    private bool disablePaths;
    private void Trample(EntityAgent a)
    {
        if (disablePaths || a.Pos.Dimension != 0 || !a.OnGround || a.Properties?.Weight is not >= 10
            || a.EntityId % 4 != (long)(api.World.ElapsedMilliseconds / 1000) % 4) return;
        try
        {
            if (!api.ModLoader.IsModEnabled("desirepaths")) { disablePaths = true; return; }
            var p = a.Pos.AsBlockPos;
            if (api.World.Claims.Get(p)?.Length > 0 || api.World.Claims.Get(p.DownCopy())?.Length > 0) return;
            foreach (var side in BlockFacing.HORIZONTALS)
                if (api.World.Claims.Get(p.AddCopy(side))?.Length > 0 || api.World.Claims.Get(p.DownCopy().AddCopy(side))?.Length > 0) return;
            if (!pathWalkers.TryGetValue(a.EntityId, out var walker))
            {
                walker = api.ClassRegistry.CreateEntityBehavior(a, "desirepaths.CreatePaths");
                if (walker == null) { disablePaths = true; return; }
                walker.Initialize(a.Properties, Vintagestory.API.Datastructures.JsonObject.FromJson("{}"));
                pathWalkers[a.EntityId] = walker;
            }
            walker.OnGameTick(1);
        }
        catch (Exception ex) { disablePaths = true; pathWalkers.Clear(); WarnSource(ex); }
    }

    private bool FollowOrder(EntityAgent a, Mind mind, double now, ref int starts)
    {
        var id = a.EntityId;
        if (!orders.TryGetValue(id, out var order)) return false;
        var (action, goal) = order;
        if (moves.ContainsKey(id))
        {
            if (mind.State == action && mind.Target is { } old && old.ItemId == goal.ItemId
                && Math.Abs(old.X-goal.X)+Math.Abs(old.Z-goal.Z) < 6) return true;
            CancelMove(id);
        }
        mind.State = action;
        mind.Last = null;
        mind.Target = goal;
        if (starts <= 0 || goal.DistanceSquared(a.Pos) <= 4) return true;
        starts--;
        StartMove(a, goal, ScentResponse.Curious, now);
        return true;
    }
}
