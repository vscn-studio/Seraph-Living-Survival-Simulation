using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private sealed class Mind(long id)
    {
        internal readonly double Courage = ((ulong)id * 11400714819323198485UL >> 48) / 65535d;
        internal string State = "Idle";
        internal Source? Target, Last;
        internal double Score, Appetite, LastSeen, Retry, Wx, Wz, NextBite, NextSniff;
        internal int Attempts, Failures;
        internal float? Pose;
        internal float Previous;
        internal bool Eating, Shared;
        internal AnimationMetaData? Animation;
        internal double EatUntil, KillUntil, InspectUntil, WithdrawUntil;
        internal long KillId;
    }

    private readonly Dictionary<long, Mind> minds = [];
    private readonly Dictionary<(int Dimension, long Herd), (Source Target, Vec3d Origin, double Until, long Reporter)> packs = [];
    private readonly Dictionary<(int Dimension, int X, int Z), List<Source>> cells = [];
    private readonly Stack<List<Source>> spare = [];
    private readonly HashSet<Source> portions = [];
    private readonly (Source Source, double Score)[] shortlist = new (Source, double)[6];
    private int cursor;
    private const string FedAt = "vsslssmodLastBite";

    private void Penalize(long id, double seconds)
    {
        if (!minds.TryGetValue(id, out var mind)) return;
        mind.Failures = Math.Min(6, mind.Failures + 1);
        mind.Retry = seconds + 4 * mind.Failures;
        mind.State = "NoPath";
    }

    private void ResetHead(long id)
    {
        if (!minds.TryGetValue(id, out var m) || !tracked.TryGetValue(id, out var entity)) return;
        if (m.Pose is { } pose && entity.Pos.HeadPitch == pose) entity.Pos.HeadPitch = m.Previous;
        if (m.Pose.HasValue) entity.WatchedAttributes.SetInt("vsslssmodSniff", 0);
        m.Pose = null;
        if (m.Animation is { } clip && entity.AnimManager is { } anim
            && anim.ActiveAnimationsByAnimCode?.GetValueOrDefault(clip.Animation) == clip)
            anim.StopAnimation(clip.Animation);
        m.Animation = null;
        m.Eating = false;
    }

    private static void Sniff(EntityAgent animal, Mind m, bool ground, double seconds)
    {
        m.Previous = animal.Pos.HeadPitch;
        m.Pose = ground ? -.62f : .36f;
        animal.Pos.HeadPitch = m.Pose.Value;
        animal.WatchedAttributes.SetInt("vsslssmodSniff", ground ? 1 : -1);
        m.State = ground ? "GroundSniff" : "AirSniff";
        m.NextSniff = seconds + 8;
    }

    private static int Cell(double x) => (int)Math.Floor(x / 64);

    private void ProcessAnimals(double seconds)
    {
        foreach (var pair in minds)
        {
            var m = pair.Value;
            if (!m.Eating && !m.Pose.HasValue) continue;
            if (m.Eating && seconds < m.EatUntil && tracked.GetValueOrDefault(pair.Key) is EntityAgent animal
                && WildAnimal(animal) && !animal.Swimming && animal.State == EnumEntityState.Active
                && animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager?.ActiveTasksBySlot[0] == null) continue;
            ResetHead(pair.Key);
        }
        foreach (var key in packs.Where(p => p.Value.Until < seconds).Select(p => p.Key).ToArray()) packs.Remove(key);
        portions.Clear();
        rescueArea.Clear();
        foreach (var list in cells.Values) { list.Clear(); if (spare.Count < 512) spare.Push(list); }
        cells.Clear();
        foreach (var s in sources)
        {
            if (s.Kind == SourceKind.Chemical) continue;
            if (NearFall(s)) rescueArea.Add(s);
            var key = (s.Dimension, Cell(s.X), Cell(s.Z));
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = spare.TryPop(out var recycled) ? recycled : [];
            list.Add(s);
        }
        var starts = 24;
        var rays = 180;
        // Resume at the first unprocessed animal when a budget runs out. Rotate
        // the first bite only after a full pass, or a 161st animal can starve.
        var count = Math.Min(animals.Count, 160);
        int processed = 0;
        for (; processed < count && rays > 0; processed++)
        {
            if (cursor >= animals.Count) cursor = 0;
            var animal = animals[cursor++];
            try { Think(animal, seconds, ref starts, ref rays); }
            catch (Exception ex) { Penalize(animal.EntityId, seconds); WarnSource(ex); }
        }
        if (processed > 0 && processed == animals.Count) cursor = (cursor + 1) % animals.Count;
    }

    // Check the entire approach, including a player standing between food and animal.
    internal static bool UnsafeApproach(EntityPos start, Source end, EntityPos player, double margin)
    {
        if (start.Dimension != player.Dimension) return false;
        var dx = end.X - start.X; var dy = end.Y - start.Y; var dz = end.Z - start.Z;
        var x = player.X - start.X; var y = player.Y - start.Y; var z = player.Z - start.Z;
        var t = Math.Clamp((dx*x + dy*y + dz*z) / Math.Max(.001, dx*dx + dy*dy + dz*dz), 0, 1);
        x -= dx*t; y -= dy*t; z -= dz*t;
        return x*x + y*y + z*z < margin*margin;
    }

    private void Think(EntityAgent animal, double seconds, ref int starts, ref int rays)
    {
        var id = animal.EntityId;
        if (!minds.TryGetValue(id, out var m)) minds[id] = m = new Mind(id);
        if (m.Eating || m.Retry > seconds && m.KillId == 0) return;
        if (cells.Count == 0 && m.KillId == 0 && m.Target == null && m.Last == null && !moves.ContainsKey(id) && viewers.Count == 0) return;
        if (m.Target is { } prior && prior.Dimension != animal.Pos.Dimension)
        { CancelMove(id); m.Last = m.Target = null; }
        var ai = animal.GetBehavior<EntityBehaviorTaskAI>();
        var active = ai?.TaskManager?.ActiveTasksBySlot[0];
        if (ai?.PathTraverser == null || active != null && active is not Movement && !Movement.Ambient(active)
            || active == null && ai.PathTraverser.Active && !moves.ContainsKey(id))
        {
            m.Last = m.Target = null;
            m.Score = 0;
            m.Shared = false;
            m.State = active?.GetType().Name ?? "ExternalAI";
            return;
        }

        var pos = animal.Pos;
        var (response, scavenger) = ProfileFor(animal);
        var hours = api.World.Calendar.TotalHours;
        m.Appetite = Appetite(animal, hours);
        if (m.Appetite <= Full || m.Last is { } remembered && NearFall(remembered)) m.Last = null;
        if (response == ScentResponse.Aggressive && m.Target is { } oldSource && NearFall(oldSource))
        {
            CancelMove(id);
            m.Target = null;
        }
        if (m.KillId != 0)
        {
            var victim = tracked.GetValueOrDefault(m.KillId);
            m.KillId = 0;
            if (seconds <= m.KillUntil && victim is { Alive: false, ShouldDespawn: false }
                && victim.Pos.Dimension == pos.Dimension && victim.Pos.SquareDistanceTo(pos) <= 9)
            {
                CancelMove(id);
                PoseMeal(animal, m, new(victim.Pos.X, victim.Pos.Y, victim.Pos.Z, pos.Dimension, SourceKind.Carcass, 0), seconds);
                return;
            }
        }
        var wind = api.World.BlockAccessor.GetWindSpeedAt(pos.AsBlockPos);
        m.Wx = wind.X;
        m.Wz = wind.Z;
        var wolf = response == ScentResponse.Aggressive && animal.HerdId > 0 && animal.Code.Path.StartsWith("wolf-");
        var pack = (pos.Dimension, animal.HerdId);
        var nose = new Vec3d(pos.X, pos.InternalY + Math.Max(.25, animal.LocalEyePos.Y), pos.Z);
        var offset = pos.InternalY - pos.Y;
        Source? best = null;
        var score = double.NegativeInfinity;
        visited.TryGetValue(id, out var progress);
        var selected = 0;
        // The longest possible trace reaches 60 * 2 * 1.5 blocks. Skip distant cells in 3D before ray tests.
        for (int x = Cell(pos.X - 180); x <= Cell(pos.X + 180); x++)
        for (int z = Cell(pos.Z - 180); z <= Cell(pos.Z + 180); z++)
        {
            if (!cells.TryGetValue((pos.Dimension, x, z), out var candidates)) continue;
            foreach (var s in candidates)
            {
                if (s.Kind == SourceKind.Downed && (response != ScentResponse.Aggressive || !mealGuards.ContainsKey(id)
                    || !fallen.TryGetValue(s.Owner!, out var site) || seconds >= site.Until
                    || site.Visitor != 0 && site.Visitor != id)) continue;
                if (response == ScentResponse.Aggressive && rescueArea.Count != 0 && rescueArea.Contains(s)) continue;
                if (s.Kind == SourceKind.Trail && progress.Owner == s.Owner && progress.Created >= s.Created) continue;
                var rank = Rank(s, pos, response, scavenger, wind.X, wind.Z, m.Appetite, m.Courage);
                if (!double.IsFinite(rank)) continue;
                if (s.Kind == SourceKind.Trail) rank -= Math.Min(.8, (hours - s.Created) * .2);
                // Evaluate strength before spending the ray budget. Earlier cells and old
                // trails must not hide a stronger fresh source in a later cell.
                if (selected == shortlist.Length && rank <= shortlist[^1].Score) continue;
                var slot = Math.Min(selected, shortlist.Length - 1);
                while (slot > 0 && rank > shortlist[slot - 1].Score)
                {
                    shortlist[slot] = shortlist[slot - 1];
                    slot--;
                }
                shortlist[slot] = (s, rank);
                if (selected < shortlist.Length) selected++;
            }
        }
        for (int i = 0; i < selected && rays > 0; i++)
        {
            var (s, rank) = shortlist[i];
            if (rank <= score) break;
            rays--;
            var lift = s.Kind is SourceKind.Fire or SourceKind.Stored or SourceKind.Trap || s.Owner == "downed"
                || s.Kind == SourceKind.Waste && s.ItemId == 0 ? .65
                : s.Kind is SourceKind.Carrier or SourceKind.Carcass ? .45 : .12;
            var end = new Vec3d(s.X, s.Y + offset + lift, s.Z);
            if (!ClearPath(api.World.BlockAccessor, nose, end))
            {
                // Allow an outdoor plume over a low ridge, never a fire through a wall.
                if (s.Kind is SourceKind.Fire or SourceKind.Downed || rays < 2 || s.DistanceSquared(pos) < 16
                    || api.World.BlockAccessor.GetRainMapHeightAt(pos.AsBlockPos) > pos.Y + 1
                    || api.World.BlockAccessor.GetRainMapHeightAt(end.AsBlockPos) > end.Y - offset + 1) continue;
                rays -= 2;
                var bend = new Vec3d((s.X + pos.X) * .5, Math.Max(nose.Y, end.Y) + 2, (s.Z + pos.Z) * .5);
                if (!ClearPath(api.World.BlockAccessor, nose, bend) || !ClearPath(api.World.BlockAccessor, bend, end)) continue;
                rank -= .45;
                if (rank <= score) continue;
            }
            best = s;
            score = rank;
        }

        m.Shared = false;
        if (best is { Kind: SourceKind.Downed } down)
        {
            m.Score = score;
            InspectFall(animal, m, down, seconds, ref starts);
            return;
        }
        if (m.Target?.Kind == SourceKind.Downed)
        {
            CancelMove(id);
            m.Target = null;
            m.InspectUntil = 0;
        }
        if (seconds < m.WithdrawUntil && moves.ContainsKey(id) && best?.Kind != SourceKind.Fire) return;
        if (wolf && best is { Kind: SourceKind.Carrier or SourceKind.Trail or SourceKind.Blood } found)
            packs[pack] = (found, pos.XYZ, seconds + 6, id);
        else if (wolf && best == null && m.Appetite > .35 && packs.TryGetValue(pack, out var report)
            && report.Reporter != id && !NearFall(report.Target) && rays > 0 && report.Origin.SquareDistanceTo(pos.XYZ) < 24 * 24 && report.Target.DistanceSquared(pos) > 4)
        {
            rays--;
            if (ClearPath(api.World.BlockAccessor, nose, report.Origin.AddCopy(0, .5, 0)))
            {
                best = report.Target;
                m.Shared = true;
                score = 1;
            }
        }

        // Investigation is not a hunt. Smell carriers from cover, never follow
        // them or run a search around their last position after they leave.
        if (response == ScentResponse.Curious && best is { Kind: not SourceKind.Fire } interest)
        {
            var wary = interest.Kind == SourceKind.Carrier
                || pigManagers.TryGetValue(id, out var defence) && defence.Withdrawing;
            if (!wary)
            {
                var pig = animal.Code.Path.StartsWith("pig-") || animal.Code.Path.StartsWith("boar-");
                var margin = (pig ? 13 : 6) - 2 * m.Courage;
                foreach (var player in playerPositions)
                    if (UnsafeApproach(pos, interest, player, margin)
                        || m.Target is { } walking && UnsafeApproach(pos, walking, player, margin))
                    { wary = true; break; }
            }
            if (wary)
            {
                CancelMove(id);
                m.Last = null; m.Target = interest; m.Score = score; m.Attempts = 0;
                m.State = "Watch";
                if (seconds >= m.NextSniff) Sniff(animal, m, false, seconds);
                return;
            }
        }
        if (best is { } detected)
        {
            m.Last = detected.Kind == SourceKind.Fire || response != ScentResponse.Aggressive ? null : detected;
            m.LastSeen = seconds;
            m.Attempts = 0;
        }
        else if (m.Last is { } last && last.Dimension == pos.Dimension && seconds - m.LastSeen < 24
            && m.Attempts < 3 && last.DistanceSquared(pos) < 180 * 180)
        {
            if (m.Target is { Kind: SourceKind.Search } previous && moves.ContainsKey(id)) best = previous;
            else
            {
                var angle = Math.Atan2(-wind.Z, -wind.X) + (m.Attempts % 2 == 0 ? 1 : -1) * (.4 + m.Courage);
                var radius = 3 + 3 * m.Attempts;
                best = new(last.X + radius * Math.Cos(angle), last.Y, last.Z + radius * Math.Sin(angle),
                    pos.Dimension, SourceKind.Search, radius);
            }
            score = 0;
        }
        if (best is not { } target)
        {
            CancelMove(id);
            m.State = "Idle"; m.Last = null; m.Target = null; m.Score = 0;
            return;
        }
        var fleeing = target.Kind == SourceKind.Fire || response == ScentResponse.Avoid;
        var close = target.DistanceSquared(pos) <= 4;
        var ground = target.Kind is SourceKind.Trail or SourceKind.Blood or SourceKind.Bait or SourceKind.Search;
        var switching = m.Target is { } old && (old.Kind != target.Kind || old.ItemId != target.ItemId
            || old.Owner != target.Owner || Math.Abs(old.X - target.X) + Math.Abs(old.Z - target.Z) > 5);
        var stronger = switching && score > m.Score + .18;
        if (moves.ContainsKey(id))
        {
            if (!(switching && (stronger || fleeing || target.Kind == SourceKind.Search) || close && !fleeing)) return;
            CancelMove(id);
        }
        m.Target = target;
        m.Score = score;
        if (close && !fleeing)
        {
            m.Failures = 0;
            m.State = "Investigate";
            if (target.Kind == SourceKind.Trail) visited[id] = (target.Owner!, target.Created);
            if (target.Kind == SourceKind.Search) m.Attempts++;
            if (target.Kind == SourceKind.Bait && TryFeed(animal, target, m, seconds)) return;
            if (seconds >= m.NextSniff) Sniff(animal, m, true, seconds);
            return;
        }
        if (!fleeing && seconds >= m.NextSniff && !stronger)
        {
            Sniff(animal, m, ground, seconds);
            return;
        }
        if (!stronger && !fleeing && animalCooldowns.TryGetValue(id, out var trigger)
            && !ScentModel.CooldownReady(seconds, trigger, ScentModel.DefaultAnimalCooldownSeconds))
        { m.State = "Alert"; return; }
        if (starts <= 0) return;
        starts--;
        if (!StartMove(animal, target, response, seconds)) return;
        if (target.Kind == SourceKind.Search) m.Attempts++;
        m.State = fleeing ? "Flee" : response == ScentResponse.Curious ? "Investigate" : target.Kind == SourceKind.Search ? "Search" : m.Shared ? "PackHunt" : "Track";
        animalCooldowns[id] = seconds;
    }

    private void CancelMove(long id)
    {
        if (moves.Remove(id, out var move)) move.Detach();
    }

    private bool TryFeed(EntityAgent animal, Source source, Mind m, double seconds)
    {
        if (seconds < m.NextBite || m.Appetite <= Full) return false;
        if (!portions.Add(source)) { m.State = "Contested"; m.NextBite = seconds + 2 - m.Courage; return true; }
        var world = api.World;
        double servings;
        if (source.ItemId != 0)
        {
            if (world.GetEntityById(source.ItemId) is not EntityItem { Alive: true, OnGround: true } item
                || item.Pos.Dimension != animal.Pos.Dimension || item.Pos.SquareDistanceTo(animal.Pos) > 4
                || !Edible(item.Itemstack)) return false;
            servings = PortionMass(item.Itemstack);
            if (item.Itemstack.StackSize == 1) item.Die(EnumDespawnReason.PickedUp);
            else { item.Itemstack.StackSize--; item.WatchedAttributes.MarkPathDirty("itemstack"); }
        }
        else
        {
            var pos = new BlockPos((int)Math.Floor(source.X), (int)Math.Floor(source.Y), (int)Math.Floor(source.Z), source.Dimension);
            if (source.Slot < 0 || world.BlockAccessor.GetBlockEntity(pos) is not BlockEntityGroundStorage storage
                || source.Slot >= storage.Inventory.Count || world.Claims.Get(pos)?.Length > 0) return false;
            var slot = storage.Inventory[source.Slot];
            if (!Edible(slot.Itemstack) || slot.TakeOut(1) is not { } taken) return false;
            servings = PortionMass(taken);
            slot.MarkDirty();
            storage.MarkDirty(true);
            if (storage.Inventory.Empty) world.BlockAccessor.SetBlock(0, pos);
        }
        EatPortion(animal, world.Calendar.TotalHours, PortionFill(animal.Properties?.Weight ?? 0, servings));
        m.Appetite = Appetite(animal, world.Calendar.TotalHours);
        PoseMeal(animal, m, source, seconds);
        return true;
    }

    internal static bool Edible(ItemStack? stack) => stack is { StackSize: > 0 } && TryClassify(stack, out var kind)
        && kind is ScentKind.RawMeat or ScentKind.RawFish or ScentKind.Offal or ScentKind.Marrow;
}
