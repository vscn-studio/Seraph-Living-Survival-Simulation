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
        internal double Radius, NextRoute, NextDen, Pressure, StartDistance, RouteUntil;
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
    private readonly Dictionary<long, (Source Goal, double Until)> retreats = [];
    private double nextSupplement;
    private int routeCursor;

    internal static bool Young(string path)
    {
        var parts = path.AsSpan();
        foreach (var range in parts.Split('-'))
            if (parts[range] is "baby" or "juvenile" or "pup" or "cub" or "calf" or "fawn" or "young" or "chick" or "kid" or "lamb")
                return true;
        return false;
    }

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
            var key = FamilyKey(a);
            if (a.HerdId <= 0 && !DenSpecies(key.Species) && !Seasonal(a.Code.Path)) continue;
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
                if (attrs.GetBool("vsslssmodTerritoryConflict"))
                {
                    attrs.SetBool("vsslssmodTerritoryConflict", false);
                    attrs.SetString("vsslssmodConflictDecision", "");
                }
                if (attrs.GetLong("vsslssmodPackHuntTarget") != 0)
                {
                    attrs.SetLong("vsslssmodPackHuntTarget", 0);
                    attrs.SetBool("vsslssmodPackHuntLeader", false);
                }
                var role = a == f.Leader ? "leader" : Young(a.Code.Path) ? "juvenile" : "adult";
                if (attrs.GetString("vsslssmodPackRole") != role) attrs.SetString("vsslssmodPackRole", role);
                if (attrs.GetLong("vsslssmodPackLeader") != (f.Leader?.EntityId ?? 0)) attrs.SetLong("vsslssmodPackLeader", f.Leader?.EntityId ?? 0);
                if (attrs.GetInt("vsslssmodPackMembers") != f.Members.Count) attrs.SetInt("vsslssmodPackMembers", f.Members.Count);
                if (attrs.GetInt("vsslssmodPackYoung") != f.Young) attrs.SetInt("vsslssmodPackYoung", f.Young);
                if (attrs.GetFloat("vsslssmodTerritoryRadius") != f.Radius) attrs.SetFloat("vsslssmodTerritoryRadius", (float)f.Radius);
                if (attrs.GetString("vsslssmodDenKind") != (f.Kind ?? "none")) attrs.SetString("vsslssmodDenKind", f.Kind ?? "none");
                if (f.Den is { } den)
                {
                    if (attrs.GetInt("vsslssmodDenX", int.MinValue) != den.X) attrs.SetInt("vsslssmodDenX", den.X);
                    if (attrs.GetInt("vsslssmodDenY", int.MinValue) != den.Y) attrs.SetInt("vsslssmodDenY", den.Y);
                    if (attrs.GetInt("vsslssmodDenZ", int.MinValue) != den.Z) attrs.SetInt("vsslssmodDenZ", den.Z);
                    if (attrs.GetInt("vsslssmodDenDimension", int.MinValue) != den.dimension) attrs.SetInt("vsslssmodDenDimension", den.dimension);
                }
                if (f.Route is { } route && f.Leader != null && route.Dimension == a.Pos.Dimension)
                {
                    var remaining = Math.Sqrt(route.DistanceSquared(a.Pos));
                    var progress = MigrationProgress(f.StartDistance, remaining);
                    if (attrs.GetFloat("vsslssmodMigrationDistance") != (float)remaining)
                        attrs.SetFloat("vsslssmodMigrationDistance", (float)remaining);
                    if (attrs.GetFloat("vsslssmodMigrationProgress") != progress)
                        attrs.SetFloat("vsslssmodMigrationProgress", progress);
                    if (attrs.GetBool("vsslssmodMigrationActive") != (remaining > 3))
                        attrs.SetBool("vsslssmodMigrationActive", remaining > 3);
                    if (a != f.Leader && a.Pos.SquareDistanceTo(f.Leader.Pos) > 49) route = At(f.Leader);
                    if (route.DistanceSquared(a.Pos) > 9 && !recovering.Contains(a.EntityId))
                        orders[a.EntityId] = ("Migrate", route);
                }
                else if (attrs.GetBool("vsslssmodMigrationActive") || attrs.GetFloat("vsslssmodMigrationDistance") > 0)
                {
                    attrs.SetBool("vsslssmodMigrationActive", false);
                    attrs.SetFloat("vsslssmodMigrationDistance", 0);
                    attrs.SetFloat("vsslssmodMigrationProgress", 0);
                }
                if (attrs.GetFloat("vsslssmodMigrationPressure") != (float)f.Pressure)
                    attrs.SetFloat("vsslssmodMigrationPressure", (float)f.Pressure);
            }
        }
        routeCursor = active.Length == 0 ? 0 : (routeCursor + 5) % active.Length;
        UpdateCarriers(seconds);
        ResolveConflicts(seconds);
        PlanPackHunts(seconds);
        SupplementWildlife(seconds);
    }

    private string? Shelter(BlockPos p, BlockPos probe)
    {
        var b = api.World.BlockAccessor;
        if (b.GetChunkAtBlockPos(p) == null || b.GetBlock(p).Id != 0 || b.GetBlock(probe.Set(p.X, p.Y + 1, p.Z)).Id != 0) return null;
        var floor = b.GetBlock(probe.Set(p.X, p.Y - 1, p.Z));
        if (!floor.SideSolid[BlockFacing.UP.Index] || floor.BlockMaterial is EnumBlockMaterial.Air or EnumBlockMaterial.Water or EnumBlockMaterial.Lava) return null;
        var roofBlock = b.GetBlock(probe.Set(p.X, p.Y + 2, p.Z));
        if (roofBlock.Id == 0 || !roofBlock.SideSolid[BlockFacing.DOWN.Index]) return null;
        var wood = roofBlock.BlockMaterial == EnumBlockMaterial.Wood;
        var exits = 0;
        foreach (var side in BlockFacing.HORIZONTALS)
        {
            var adjacent = probe.Set(p.X, p.Y, p.Z).Add(side);
            var wall = b.GetBlock(adjacent);
            if (wall.Id == 0 && b.GetBlock(adjacent.Up()).Id == 0) exits++;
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
        var probe = center.Copy();
        if (f.Den is { } saved)
        {
            if (api.World.BlockAccessor.GetChunkAtBlockPos(saved) == null) return;
            if ((f.Kind = Shelter(saved, probe)) != null && Available(saved)) { f.NextDen = seconds + 45; return; }
            f.Den = null;
            f.Kind = null;
            data.RemoveAttribute("seraphDenX");
        }
        // Scan a bounded slice of a permuted 65 x 65 footprint per family.
        var candidate = center.Copy();
        for (int n = 0; n < 32; n++)
        {
            var i = f.Scan++ * 67 % 4225;
            var p = candidate.Set(center.X + i % 65 - 32, center.Y, center.Z + i / 65 - 32);
            for (int dy = -4; dy <= 4; dy++)
            {
                p.Y = center.Y + dy;
                if (Shelter(p, probe) is not { } kind || !Available(p)) continue;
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

    private static void PlayEcologyAnimation(EntityAgent animal, string requested)
    {
        if (animal.AnimManager is not { } manager) return;
        var available = animal.Properties?.Client?.Animations?.FirstOrDefault(a =>
            string.Equals(a.Code, requested, StringComparison.OrdinalIgnoreCase));
        if (available is not null) manager.StartAnimation(available.Clone().Init());
    }

    private void PlanPackHunts(double seconds)
    {
        var sightBudget = 36;
        foreach (var family in families.Values)
        {
            if (sightBudget <= 0) break;
            if (!IsWolf(family) || family.Leader is not { } leader || !Available(leader)
                || family.Young > 0 && family.Adults < 2) continue;
            EntityAgent? prey = null;
            var best = 30d * 30;
            foreach (var p in animalsForHunt)
            {
                if (p.Pos.Dimension != leader.Pos.Dimension || !WildAnimal(p)) continue;
                var d = p.Pos.SquareDistanceTo(leader.Pos);
                if (d >= best || !Hunts(leader.Code.Path, p.Code.Path)
                    || !CanHuntNow(leader, seconds, p, commit: false)) continue;
                if (--sightBudget < 0) break;
                if (!ClearPath(api.World.BlockAccessor, leader.Pos.XYZ.Add(0, .8, 0),
                    p.Pos.XYZ.Add(0, p.SelectionBox.Y2 * .55, 0), collision: true)) continue;
                prey = p;
                best = d;
            }
            if (prey == null) continue;
            // Spawn order and the order of the tracked dictionary can differ.
            family.Members.Sort((a, b) => a.EntityId.CompareTo(b.EntityId));
            var rank = 0;
            foreach (var hunter in family.Members)
            {
                if (hunter != leader && (!Available(hunter) || hunter.Pos.SquareDistanceTo(leader.Pos) > 32 * 32)) continue;
                if (!CanHuntNow(hunter, seconds, prey)) continue;
                var distance = hunter.Pos.SquareDistanceTo(prey.Pos);
                var slot = hunter == leader ? 0 : ++rank;
                var intercept = PackIntercept(prey.Pos.X, prey.Pos.Z, leader.Pos.X, leader.Pos.Z,
                    distance <= 25 ? 0 : slot, family.Adults);
                var flank = new Source(intercept.X, prey.Pos.Y, intercept.Z, prey.Pos.Dimension, SourceKind.LivePrey, 18,
                    ItemId: prey.EntityId, Owner: prey.Code.Path);
                orders[hunter.EntityId] = ("PackHunt", flank);
                hunter.WatchedAttributes.SetLong("vsslssmodPackHuntTarget", prey.EntityId);
                hunter.WatchedAttributes.SetBool("vsslssmodPackHuntLeader", hunter == leader);
                if (distance < 6) QueueBite(hunter, prey, seconds);
            }
        }

        bool Available(EntityAgent a) => !orders.ContainsKey(a.EntityId) && AvailableHunter(a, seconds)
            && !a.WatchedAttributes.GetBool("vsslssmodTerritoryConflict")
            && !(minds.TryGetValue(a.EntityId, out var mind) && (mind.ReactionUntil > seconds || mind.Retry > seconds));
    }

    private void ResolveConflicts(double seconds)
    {
        foreach (var (id, retreat) in retreats.ToArray())
        {
            if (retreat.Until <= seconds || !tracked.ContainsKey(id)) retreats.Remove(id);
            else orders[id] = ("Withdraw", retreat.Goal);
        }
        var groups = families.Where(p => p.Value.Leader != null && (p.Key.Id > 0 || p.Value.Den != null) && ConflictSpecies(p.Key.Species)).ToArray();
        for (var i = 0; i < groups.Length; i++)
        for (var j = i + 1; j < groups.Length; j++)
        {
            var first = groups[i]; var second = groups[j];
            if (first.Key.Dimension != second.Key.Dimension || first.Key.Species != second.Key.Species) continue;
            var a = first.Value; var b = second.Value;
            if (b.Adults > a.Adults || b.Adults == a.Adults && b.Leader!.EntityId < a.Leader!.EntityId) (a,b) = (b,a);
            var leader = a.Leader!; var opponent = b.Leader!;
            var distance = leader.Pos.SquareDistanceTo(opponent.Pos);
            if (distance > Math.Min(18*18, Math.Pow((a.Radius + b.Radius) * .4, 2))
                || Busy(leader, seconds) || Busy(opponent, seconds)
                || leader.WatchedAttributes.GetBool("vsslssmodTerritoryConflict")
                || opponent.WatchedAttributes.GetBool("vsslssmodTerritoryConflict")
                || !ClearPath(api.World.BlockAccessor, leader.Pos.XYZ.Add(0,.6,0), opponent.Pos.XYZ.Add(0,.6,0), collision: true)) continue;

            var fight = a.Adults == b.Adults && a.Young + b.Young == 0 && HasWolfTasks(leader)
                && ReadyForConflict(leader, seconds) && ReadyForConflict(opponent, seconds) && Contact(leader, opponent, false);
            foreach (var member in a.Members) SetDecision(member, fight ? "fight" : "challenge");
            foreach (var member in b.Members) SetDecision(member, fight ? "fight" : b.Young > 0 ? "protect-and-yield" : "yield");
            if (fight)
            {
                QueueBite(leader, opponent, seconds, territorial: true);
                continue;
            }
            var dx = opponent.Pos.X - leader.Pos.X; var dz = opponent.Pos.Z - leader.Pos.Z;
            var length = Math.Max(.1, Math.Sqrt(dx * dx + dz * dz));
            var retreat = new Source(opponent.Pos.X + dx / length * 12, opponent.Pos.Y,
                opponent.Pos.Z + dz / length * 12, opponent.Pos.Dimension, SourceKind.Search, 10);
            foreach (var member in b.Members)
            {
                Disengage(member, seconds);
                retreats[member.EntityId] = (retreat, seconds + 10);
                orders[member.EntityId] = ("Withdraw", retreat);
            }
        }
        static void SetDecision(EntityAgent a, string decision)
        {
            a.WatchedAttributes.SetBool("vsslssmodTerritoryConflict", true);
            a.WatchedAttributes.SetString("vsslssmodConflictDecision", decision);
        }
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
        var preyCount = tracked.Values.OfType<EntityAgent>().Count(a => WildAnimal(a) && a.Pos.Dimension == source.Pos.Dimension
            && a.Pos.SquareDistanceTo(source.Pos) < 16384 && (ScentModel.FoodRole(a.Code?.ToString())
                & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) != 0);
        var predatorCount = tracked.Values.OfType<EntityAgent>().Count(a => WildAnimal(a) && a.Pos.Dimension == source.Pos.Dimension
            && a.Pos.SquareDistanceTo(source.Pos) < 16384 && ScentModel.FoodRole(a.Code?.ToString()).HasFlag(FoodChainRole.Predator));
        var predatorAttraction = preyCount >= 8 && predatorCount == 0 && rng.NextDouble() < .35
            && api.World.Config.GetString("creatureHostility", "aggressive") != "off";
        var regionalPreyCodes = tracked.Values.OfType<EntityAgent>()
            .Where(a => a.Alive && WildAnimal(a) && a.Code is not null && a.Pos.Dimension == source.Pos.Dimension
                && a.Pos.SquareDistanceTo(source.Pos) < 16384
                && (ScentModel.FoodRole(a.Code.ToString()) & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) != 0)
            .Select(a => a.Code!.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var spawnCodes = predatorAttraction ? new[] { "game:wolf-eurasian-adult-male" }
            : regionalPreyCodes.Concat(new[] { "game:hare-european-adult-male", "game:chicken-rooster" })
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(_ => rng.Next()).Take(6).ToArray();
        if (!predatorAttraction && preyCount >= 12) return;
        var candidates = spawnCodes.Select(code => api.World.GetEntityType(new AssetLocation(code)))
            .Where(t => t?.Server?.SpawnConditions?.Runtime != null && !Young(t.Code.Path)).ToArray();
        for (var attempt = 0; attempt < 14; attempt++)
        {
            var angle = rng.NextDouble() * Math.PI * 2;
            var radius = predatorAttraction ? rng.Next(100, 125) : rng.Next(68, 105);
            var p = source.Pos.AsBlockPos.AddCopy((int)(Math.Cos(angle)*radius), 0, (int)(Math.Sin(angle)*radius));
            foreach (var type in candidates)
            {
                var rules = type!.Server!.SpawnConditions!.Runtime!;
                if (!ValidBirthplace(p, type, rules, predatorAttraction)) continue;
                var group = new List<(EntityProperties Type, BlockPos Position)> { (type, p.Copy()) };
                var limit = predatorAttraction ? 3 : Math.Min(3, 12 - preyCount);
                if (rules.Companions != null)
                    foreach (var code in rules.Companions.OrderBy(code => Young(code.Path)))
                    {
                        if (group.Count >= limit) break;
                        var companion = api.World.GetEntityType(code);
                        if (companion == null || Young(code.Path) && group.Count < 2) continue;
                        for (int k = 0; k < 5; k++)
                        {
                            var q = p.AddCopy(rng.Next(-4,5),0,rng.Next(-4,5));
                            if (group.Any(g => Math.Abs(g.Position.X - q.X) + Math.Abs(g.Position.Z - q.Z) < 2)
                                || !ValidBirthplace(q, companion, rules, predatorAttraction) || Math.Abs(p.Y - q.Y) > 2) continue;
                            group.Add((companion, q));
                            break;
                        }
                    }
                if (predatorAttraction && group.Count < 2) continue;
                var herd = api.World.Rand.Next(1, int.MaxValue);
                foreach (var member in group)
                {
                    if (api.ClassRegistry.CreateEntity(member.Type) is not EntityAgent entity) continue;
                    var site = member.Position;
                    entity.Pos.SetPosWithDimension(new Vec3d(site.X + .5, site.InternalY, site.Z + .5));
                    entity.HerdId = herd;
                    entity.Attributes.SetString("origin", "seraph-ecology");
                    api.World.SpawnEntity(entity);
                }
                return;
            }
        }
    }

    private bool ValidBirthplace(BlockPos p, EntityProperties type, RuntimeSpawnConditions rules, bool predator)
    {
        var blocks = api.World.BlockAccessor;
        if (p.dimension != 0 || blocks.GetChunkAtBlockPos(p) == null) return false;
        p.Y = blocks.GetRainMapHeightAt(p) + 1;
        if (p.Y < 2 || p.Y + 2 >= blocks.MapSizeY || blocks.GetChunkAtBlockPos(p) == null) return false;
        var floor = p.DownCopy();
        if (api.World.Claims?.Get(p)?.Length > 0 || api.World.Claims?.Get(floor)?.Length > 0) return false;
        if (api.World.DefaultSpawnPosition is { } spawn
            && (p.X - spawn.X)*(p.X - spawn.X) + (p.Z - spawn.Z)*(p.Z - spawn.Z) < 96*96) return false;
        var place = new Vec3d(p.X+.5,p.InternalY,p.Z+.5);
        foreach (var player in api.World.AllOnlinePlayers)
            if (player.Entity is { } other && other.Pos.Dimension == p.dimension
                && (other.Pos.SquareDistanceTo(place) < (predator ? 96*96 : 64*64)
                    || !other.CanSpawnNearby(type, place, rules))) return false;
        var substrate = blocks.GetBlock(floor);
        if (!substrate.SideSolid[BlockFacing.UP.Index] || substrate.IsLiquid()
            || !substrate.CanCreatureSpawnOn(blocks, floor, type, rules) || !rules.CanSpawnInside(blocks.GetBlock(p))
            || blocks.GetBlock(p.UpCopy()).GetCollisionBoxes(blocks, p.UpCopy()) is { Length: > 0 }) return false;
        var light = blocks.GetLightLevel(p, rules.LightLevelType);
        var climate = blocks.GetClimateAt(p, rules.ClimateValueMode);
        return light >= rules.MinLightLevel && light <= rules.MaxLightLevel && climate != null && rules.MatchesClimate(climate) && rules.MatchesForestation(climate);
    }

    // Progressive Bleeding scales the control vector before ground physics.
    // Read the actual configured multiplier only for wounded animals, once per sample.
    private static double ExternalWoundSpeed(EntityAgent animal)
    {
        if (!animal.Attributes.GetBool("progressivebleeding:wounded")
            || animal.GetBehavior("progressivebleeding") is not { } behavior) return 1;
        try
        {
            return behavior.GetType().GetProperty("SpeedMultiplier")?.GetValue(behavior) is float speed
                && speed is > 0 and <= 1 ? speed : 1;
        }
        catch (System.Reflection.TargetInvocationException) { return 1; }
    }

    internal static double WildlifeMobility(double age, double health, bool bleeding, double fatigue, double external)
    {
        // A wound, its blood trail and the external bleed effect describe the same injury.
        var injury = Math.Min(.55 + .45 * health, bleeding ? .85 : 1);
        var residual = Math.Min(injury, external) / external;
        return Math.Clamp(age * residual * (1 - .35 * fatigue), .25, 1);
    }

    private void UpdateFatigue(EntityAgent animal, double seconds)
    {
        var old = animal.WatchedAttributes.GetDouble("vsslssmodFatigue");
        var next = old;
        var position = animal.Pos.XYZ;
        var bleeding = AnimalBleeding(animal);
        var health = animal.WatchedAttributes.GetTreeAttribute("health");
        var healthRatio = health?.GetFloat("maxhealth") > 0
            ? Math.Clamp(health.GetFloat("currenthealth") / health.GetFloat("maxhealth"), 0, 1) : 1;
        var age = ScentModel.AgeMobility(animal.Code?.Path);
        if (ecologyPositions.TryGetValue(animal.EntityId, out var last))
        {
            var distance = Math.Sqrt(position.SquareDistanceTo(last.Position));
            var dt = Math.Clamp(seconds - last.Time, 0, 3);
            var speed = distance / Math.Max(.25, dt);
            var effort = Math.Clamp(speed / (4.5 * age), 0, 1.5);
            // Path jitter and slow walking are not sustained exertion.
            next = Math.Clamp(old + (speed > 1.1 || hauls.ContainsKey(animal.EntityId) && distance > .02
                ? dt * (.004 + (hauls.GetValueOrDefault(animal.EntityId)?.Drag == true ? .024 : .012) * effort + (bleeding ? .006 : 0) + (1 - healthRatio) * .01)
                : -dt * (speed < .15 ? .02 : .008)), 0, 1);
            if (old != next) animal.WatchedAttributes.SetDouble("vsslssmodFatigue", next);
            if (distance > .5 && distance < 9) Trample(animal);
        }
        if (ShouldRecover(old, next, recovering.Contains(animal.EntityId))) recovering.Add(animal.EntityId);
        else recovering.Remove(animal.EntityId);
        var mobility = (float)WildlifeMobility(age, healthRatio, bleeding, next, ExternalWoundSpeed(animal));
        if (animal.WatchedAttributes.GetFloat("vsslssmodWildlifeSpeedFactor") != mobility)
            animal.WatchedAttributes.SetFloat("vsslssmodWildlifeSpeedFactor", mobility);
        if (recovering.Contains(animal.EntityId) && mealGuards.TryGetValue(animal.EntityId, out var guard))
            guard.Recheck();
        ecologyPositions[animal.EntityId] = (position, seconds);
    }

    internal static bool ShouldRecover(double previous, double current, bool recovering)
        => recovering ? current > .52 : current >= .88 || previous >= .88;

    internal static Vec3d PackIntercept(double preyX, double preyZ, double leaderX, double leaderZ, int rank, int members)
    {
        if (rank <= 0 || members <= 1) return new(preyX, 0, preyZ);
        var angleToLeader = Math.Atan2(leaderZ - preyZ, leaderX - preyX);
        var flank = (rank - 1) % 4;
        var offsets = new[] { Math.PI / 2, -Math.PI / 2, Math.PI, Math.PI / 3 };
        var angle = angleToLeader + offsets[flank];
        var radius = 2.6 + .35 * ((rank - 1) / 4);
        return new(preyX + Math.Cos(angle) * radius, 0, preyZ + Math.Sin(angle) * radius);
    }

    internal static double TerritoryRadius(int adults, int young)
        => Math.Clamp(18 + Math.Max(1, adults) * 6 + Math.Min(young, 4) * 2, 18, 72);

    internal static string SpeciesKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "unknown";
        var start = 0;
        while (start < path.Length && path[start] == '-') start++;
        if (start == path.Length) return path;
        var end = path.IndexOf('-', start);
        return end < 0 ? path[start..] : path[start..end];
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
            !(code.Path.StartsWith("soilpath-", StringComparison.Ordinal) || code.Path.StartsWith("soilpathslab-", StringComparison.Ordinal))) return 0;
        return Math.Clamp((block.WalkSpeedMultiplier - 1) * 10, 0, 2);
    }

    internal static float MigrationProgress(double initial, double remaining)
        => initial > 3 && double.IsFinite(remaining) ? (float)Math.Clamp((initial - remaining) / (initial - 3), 0, 1) : 0;

    private void PlanMigration(Family family, EntityAgent leader, double seconds)
    {
        var pos = leader.Pos.AsBlockPos;
        var blocks = api.World.BlockAccessor;
        var calendar = api.World.Calendar;
        family.NextRoute = seconds + 12;
        var yearDays = Math.Max(1, calendar.DaysPerYear);
        var month = Math.Clamp(1 + (int)Math.Floor(calendar.DayOfYear * 12d / yearDays), 1, 12);
        var currentTemp = blocks.GetClimateAt(pos, EnumGetClimateMode.NowValues)?.Temperature ?? 10;
        var temp = currentTemp;
        family.Pressure = MigrationPressure(leader.Code.Path, month, temp);
        if (family.Route is { } existing && existing.Dimension == leader.Pos.Dimension)
        {
            if (existing.DistanceSquared(leader.Pos) <= 9)
            {
                // Allow stragglers to reach the same waypoint before the next leg.
                family.NextRoute = seconds + 15 + (1 - family.Pressure) * 50;
                family.Route = null;
                return;
            }
            if (seconds < family.RouteUntil && !(minds.GetValueOrDefault(leader.EntityId)?.Failures >= 2)) return;
        }
        family.Route = null;
        if (family.Pressure >= .10)
        {
            var warming = temp < 9 || temp < 18 && month is 3 or 4 or 5 or 10 or 11;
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
                if (temp > 27 && t > temp + .5 || temp < -5 && t < temp - .5) continue;
                var score = Math.Abs(temp - 12) - Math.Abs(t - 12) + Math.Cos(angle-bearing)*2
                    + TrailPreference(floor) - Math.Abs(p.Y - pos.Y)*.3;
                if (!disablePaths)
                {
                    // Score the travelled corridor too. A trail need not end
                    // exactly under the final waypoint to be useful.
                    for (var step = 1; step <= 3; step++)
                    {
                        var via = pos.AddCopy((p.X - pos.X)*step/4, 0, (p.Z - pos.Z)*step/4);
                        if (blocks.GetChunkAtBlockPos(via) == null) continue;
                        via.Y = blocks.GetRainMapHeightAt(via);
                        score += TrailPreference(blocks.GetBlock(via)) * .6;
                    }
                }
                if (score <= best) continue;
                best = score;
                family.Route = new(p.X+.5, p.Y, p.Z+.5, p.dimension, SourceKind.Search, 16);
            }
        }
        family.StartDistance = family.Route is { } route ? Math.Sqrt(route.DistanceSquared(leader.Pos)) : 0;
        family.RouteUntil = seconds + 55;
    }

    private readonly Dictionary<long, EntityBehavior> pathWalkers = [];
    private bool disablePaths;
    private void Trample(EntityAgent a)
    {
        if (disablePaths || a.Pos.Dimension != 0 || !a.OnGround || a.Properties?.Weight is not >= 10
            || a.EntityId % 4 != (long)(api.World.ElapsedMilliseconds / 1000) % 4) return;
        try
        {
            if (!api.ModLoader.IsModEnabled("desirepaths")
                || api.ClassRegistry.GetEntityBehaviorClass("desirepaths.CreatePaths") == null)
            {
                // Removal mode intentionally unregisters the behaviour.
                disablePaths = true;
                return;
            }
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
        var approach = action is "Retrieve" or "DenFeed" or "PackHunt";
        var close = approach ? tracked.TryGetValue(goal.ItemId, out var body) && Contact(a, body, false)
            : goal.DistanceSquared(a.Pos) <= 4;
        if (moves.TryGetValue(id, out var currentMove))
        {
            if (!close && mind.State == action && mind.Target is { } old && old.ItemId == goal.ItemId)
            {
                if (Math.Abs(old.X-goal.X)+Math.Abs(old.Z-goal.Z) < (approach ? 1.5 : 6)) return true;
                if (action == "PackHunt" && currentMove.Pursuit)
                {
                    if (currentMove.Redirect(goal)) mind.Target = goal;
                    return true;
                }
            }
            CancelMove(id);
        }
        mind.Score = goal.Kind == SourceKind.LivePrey ? 3 / (1 + Math.Sqrt(goal.DistanceSquared(a.Pos)) / 18) : 0;
        mind.Shared = action == "PackHunt" && !a.WatchedAttributes.GetBool("vsslssmodPackHuntLeader");
        mind.State = action;
        mind.Last = null;
        mind.Target = goal;
        if (close)
        {
            mind.Failures = 0;
            if (action == "DenFeed" && tracked.TryGetValue(goal.ItemId, out var food))
                TakeDenPortion(a, food, goal, mind, now);
            return true;
        }
        if (starts <= 0 || mind.Retry > now && action != "Withdraw") return true;
        starts--;
        StartMove(a, goal, action == "PackHunt" ? ScentResponse.Aggressive : ScentResponse.Curious, now, approach);
        return true;
    }
}
