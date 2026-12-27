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
        internal double InvestigationUntil;
        internal Source? Investigated;
        internal long KillId;
        internal Source? Reaction;
        internal double ReactionUntil, ProvokedUntil;
        internal HuntWindow Hunt;
        internal Alert Alert;
        internal double AlertUntil, ContactAt, ContactHours, ProbeAfter;
    }

    private readonly Dictionary<long, Mind> minds = [];
    private readonly Dictionary<(int Dimension, long Herd), (Source Target, Vec3d Origin, double Until, long Reporter)> packs = [];
    private readonly Dictionary<(int Dimension, int X, int Z), List<Source>> cells = [];
    private readonly Stack<List<Source>> spare = [];
    private readonly HashSet<Source> portions = [];
    private readonly (Source Source, double Score)[] shortlist = new (Source, double)[6];
    private int cursor;
    private const string FedAt = "vsslssmodLastBite";

    internal void ReactToAnimalDamage(EntityAgent animal, DamageSource damage)
    {
        if (!animal.Alive || animal.State != EnumEntityState.Active) return;
        var cause = damage.GetCauseEntity();
        if (cause is not EntityAgent attacker || cause == animal || cause.Pos.Dimension != animal.Pos.Dimension
            || cause is not EntityPlayer && SpeciesKey(cause.Code?.Path) == SpeciesKey(animal.Code.Path)) return;
        var retaliation = ProfileFor(animal).Response == ScentResponse.Aggressive && !Young(animal.Code.Path)
            && (cause is EntityPlayer || Biological(attacker) && WildAnimal(attacker));
        if (cause is EntityPlayer player && (!EligiblePlayer(player)
            || !HostileToPlayer(api.World.Config?.GetString("creatureHostility"), true))) return;
        var now = api.World.ElapsedMilliseconds / 1000d;
        ResetHead(animal.EntityId);
        Drop(animal.EntityId);
        pendingBites.Remove(animal.EntityId);
        if (!minds.TryGetValue(animal.EntityId, out var mind)) minds[animal.EntityId] = mind = new Mind(animal.EntityId);
        var kind = cause is EntityPlayer ? SourceKind.Carrier : SourceKind.LivePredator;
        var owner = cause is EntityPlayer ownerPlayer ? ownerPlayer.PlayerUID : cause.Code?.Path;
        mind.Reaction = new Source(cause.Pos.X, cause.Pos.Y, cause.Pos.Z, cause.Pos.Dimension, kind,
            18, Owner: owner, ItemId: cause.EntityId);
        mind.ReactionUntil = now + (retaliation && cause is not EntityPlayer ? 6 : 12);
        mind.ProvokedUntil = retaliation ? now + 6 : 0;
        mind.Retry = 0;
        mind.Last = null;
        mind.Target = mind.Reaction;
        mind.State = "Alert";
        if (retaliation)
        {
            disengaged.Remove(animal.EntityId);
            retreats.Remove(animal.EntityId);
            orders.Remove(animal.EntityId);
            mind.WithdrawUntil = mind.InspectUntil = 0;
            if (mind.Alert.Source.Kind == SourceKind.Weapon)
            {
                mind.Alert = default;
                mind.AlertUntil = 0;
            }
        }
        CancelMove(animal.EntityId);
        // Keep a native strike already aimed at the attacker. Release unrelated
        // stock tasks in both movement and attack slots, never a mod's derived task.
        if (animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is not { } manager) return;
        if (manager.ActiveTasksBySlot[0] is { } active && Movement.Ambient(active)) manager.StopTask(0);
        if (retaliation && mealGuards.TryGetValue(animal.EntityId, out var guard)) guard.Recheck();
    }

    private bool TryReaction(EntityAgent animal, Mind mind, (ScentResponse Response, bool Scavenger) profile,
        double seconds, ref int starts)
    {
        if (mind.Reaction is not { } reaction || seconds >= mind.ReactionUntil)
        {
            mind.Reaction = null;
            return false;
        }
        var threat = tracked.GetValueOrDefault(reaction.ItemId) ?? api.World.GetEntityById(reaction.ItemId);
        if (threat is not EntityAgent { Alive: true } target || target.Pos.Dimension != animal.Pos.Dimension
            || target is EntityPlayer p && (!EligiblePlayer(p) || !HostileToPlayer(api.World.Config?.GetString("creatureHostility"),
                FacingAttacker(mind, p, seconds)) || target.Pos.SquareDistanceTo(animal.Pos) > 24 * 24))
        {
            mind.Reaction = null;
            return false;
        }
        var distance = target.Pos.SquareDistanceTo(animal.Pos);
        reaction = reaction with { X = target.Pos.X, Y = target.Pos.Y, Z = target.Pos.Z };
        var retaliate = profile.Response == ScentResponse.Aggressive && !Young(animal.Code.Path)
            && (target is EntityPlayer || mind.ProvokedUntil > seconds && Biological(target) && WildAnimal(target));
        mind.Target = reaction;
        mind.Score = 10;
        // After fleeing past a planted torch's outer edge a sprint can cross the
        // entire ring between hazard samples. Check the same cover as native seek
        // before starting or redirecting a pursuit. Only impact consumes a counter.
        if (retaliate && target is EntityPlayer && !PermitAttack(animal, target, seconds, contact: false))
        {
            CancelMove(animal.EntityId);
            mind.State = "Watch";
            return true;
        }
        if (retaliate && distance <= 6 && Contact(animal, target, false))
        {
            CancelMove(animal.EntityId);
            Face(animal, reaction);
            mind.State = "Attack";
            QueueBite(animal, target, seconds);
            return true;
        }
        if (moves.TryGetValue(animal.EntityId, out var pursuit))
        {
            if (pursuit.Pursuit && retaliate)
            {
                if (reaction.DistanceSquared(new EntityPos(mind.Reaction.Value.X, mind.Reaction.Value.Y, mind.Reaction.Value.Z)) > 1
                    && pursuit.Redirect(reaction)) mind.Reaction = reaction;
                mind.State = "Pursue";
                return true;
            }
            if (!retaliate) return true;
            CancelMove(animal.EntityId);
        }
        if (starts <= 0) return true;
        starts--;
        mind.Reaction = reaction;
        if (StartMove(animal, reaction, retaliate ? ScentResponse.Aggressive : ScentResponse.Avoid, seconds, approach: retaliate))
            mind.State = retaliate ? "Pursue" : "Flee";
        else mind.State = "Alert";
        return true;
    }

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
        if (m.Eating && entity.WatchedAttributes.GetBool("vsslssmodDenFeeding"))
            entity.WatchedAttributes.SetBool("vsslssmodDenFeeding", false);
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
        rescueArea.Clear();
        foreach (var list in cells.Values) { list.Clear(); if (spare.Count < 512) spare.Push(list); }
        cells.Clear();
        foreach (var s in sources)
        {
            if (s.Kind is SourceKind.Chemical or SourceKind.Fire) continue;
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
        if (Alarmed(id, seconds))
        {
            RespondToThreat(animal, m, seconds, ref starts);
            return;
        }
        if (m.WithdrawUntil > seconds)
        { m.State = "Withdraw"; m.Last = null; return; }
        if (m.Eating || m.Retry > seconds && m.KillId == 0 && m.ReactionUntil <= seconds && !orders.ContainsKey(id)) return;
        if (m.Target is { } prior && prior.Dimension != animal.Pos.Dimension)
        { CancelMove(id); m.Last = m.Target = null; }
        // Some third-party animals expose no PathTraverser at all. They still
        // need an immediate close-range retaliation when hurt, while movement
        // remains owned by their own AI.
        if (m.Reaction is { } rawReaction && seconds < m.ReactionUntil
            && animal.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser == null
            && tracked.GetValueOrDefault(rawReaction.ItemId) is EntityAgent { Alive: true } rawTarget)
        {
            var rawProfile = ProfileFor(animal).Response;
            if (rawProfile == ScentResponse.Aggressive
                && rawTarget.Pos.Dimension == animal.Pos.Dimension
                && rawTarget.Pos.SquareDistanceTo(animal.Pos) <= 3.4 * 3.4)
            {
                Face(animal, rawReaction);
                m.State = "Attack";
                QueueBite(animal, rawTarget, seconds);
            }
            else m.State = rawProfile == ScentResponse.Avoid ? "Flee" : "Alert";
            return;
        }
        var ai = animal.GetBehavior<EntityBehaviorTaskAI>();
        var active = ai?.TaskManager?.ActiveTasksBySlot[0];
        var nativeTaskActive = active != null && active is not Movement && !Movement.Ambient(active);
        if (ai?.PathTraverser == null || nativeTaskActive
            || active == null && ai.PathTraverser.Active && !moves.ContainsKey(id))
        {
            m.Last = m.Target = null;
            m.Score = 0;
            m.Shared = false;
            m.State = active?.GetType().Name ?? "ExternalAI";
            return;
        }
        if (orders.TryGetValue(id, out var urgent) && urgent.Action == "Withdraw")
        {
            FollowOrder(animal, m, seconds, ref starts);
            return;
        }
        if (disengaged.GetValueOrDefault(id) > seconds)
        {
            m.State = "Withdraw"; m.Last = m.Target = null; m.Score = 0;
            return;
        }
        var pos = animal.Pos;
        var (response, scavenger) = ProfileFor(animal);
        var hours = api.World.Calendar.TotalHours;
        m.Appetite = Appetite(animal, hours);
        if (m.Appetite <= Full || m.Last is { } recalled && NearFall(recalled)) m.Last = null;
        if (TryReaction(animal, m, (response, scavenger), seconds, ref starts)) return;
        if (FollowOrder(animal, m, seconds, ref starts)) return;
        if (m.State is "PackHunt" or "Carry" or "Drag" or "Migrate" or "Retrieve" or "DenFeed") CancelMove(id);
        var resting = recovering.Contains(id) && response != ScentResponse.Avoid;
        if (resting)
        {
            m.Last = null;
            if ((RoleOf(animal.Code.Path) & (FoodChainRole.Omnivore | FoodChainRole.Predator)) == 0)
            {
                CancelMove(id);
                m.State = "Rest"; m.Target = null; m.Score = 0;
                return;
            }
        }
        if (response == ScentResponse.Aggressive && m.Target is { } oldSource && NearFall(oldSource))
        {
            CancelMove(id);
            m.Target = null;
        }
        if (!resting && m.KillId != 0)
        {
            var victim = tracked.GetValueOrDefault(m.KillId);
            m.KillId = 0;
            if (seconds <= m.KillUntil && victim is { Alive: false, ShouldDespawn: false }
                && victim.Pos.Dimension == pos.Dimension && victim.Pos.SquareDistanceTo(pos) <= 9)
            {
                CancelMove(id);
                var carcass = new Source(victim.Pos.X, victim.Pos.Y, victim.Pos.Z, pos.Dimension, SourceKind.Carcass,
                    60 * ScentModel.QuantityFactor(1, (victim.Properties?.Weight ?? 0) / 50), ItemId: victim.EntityId);
                m.Target = carcass;
                if (TryFeedNearCarcass(animal, carcass, m, seconds)) return;
                Face(animal, carcass);
                if (seconds >= m.NextSniff) Sniff(animal, m, true, seconds);
                m.State = "Investigate";
                m.Investigated = carcass;
                m.InvestigationUntil = seconds + 18;
                return;
            }
        }
        var wind = api.World.BlockAccessor.GetWindSpeedAt(pos.AsBlockPos);
        m.Wx = wind.X;
        m.Wz = wind.Z;
        var wolf = response == ScentResponse.Aggressive && animal.HerdId > 0 && animal.Code.Path.StartsWith("wolf-", StringComparison.Ordinal);
        var pack = (pos.Dimension, animal.HerdId);
        var nose = new Vec3d(pos.X, pos.InternalY + Math.Max(.25, animal.LocalEyePos.Y), pos.Z);
        var offset = pos.InternalY - pos.Y;
        Source? best = null;
        var score = double.NegativeInfinity;
        visited.TryGetValue(id, out var progress);
        var selected = 0;
        var fatigue = animal.WatchedAttributes.GetDouble("vsslssmodFatigue");
        var available = response != ScentResponse.Avoid && AvailableHunter(animal, seconds);
        // The largest scent radius is 60 blocks with a 1.5 downwind multiplier.
        // Two 64-block cells of padding cover every source at that distance.
        for (int x = Cell(pos.X - 128); x <= Cell(pos.X + 128); x++)
        for (int z = Cell(pos.Z - 128); z <= Cell(pos.Z + 128); z++)
        {
            if (!cells.TryGetValue((pos.Dimension, x, z), out var candidates)) continue;
            foreach (var s in candidates)
            {
                if (IsCarrion(s.Kind) && s.ItemId != 0 && tracked.GetValueOrDefault(s.ItemId)?.WatchedAttributes.GetBool("vsslssmodCarried") == true) continue;
                if (s.ItemId == animal.EntityId) continue;
                if (resting && s.Kind != SourceKind.LivePrey) continue;
                var liveHunter = s.Kind == SourceKind.LivePrey;
                if (liveHunter && (!available || !Hunts(animal.Code?.Path, s.Owner))) continue;
                if (s.Kind == SourceKind.LivePredator && response != ScentResponse.Avoid) continue;
                if (s.Kind == SourceKind.Downed && (response != ScentResponse.Aggressive || !mealGuards.ContainsKey(id)
                    || !fallen.TryGetValue(s.Owner!, out var site) || seconds >= site.Until
                    || site.Visitor != 0 && site.Visitor != id)) continue;
                if (response == ScentResponse.Aggressive && rescueArea.Count != 0 && rescueArea.Contains(s)) continue;
                if (s.Kind == SourceKind.Trail && progress.Owner == s.Owner && progress.Created >= s.Created) continue;
                var rank = Rank(s, pos, response, scavenger, wind.X, wind.Z, m.Appetite, m.Courage, liveHunter);
                if (!double.IsFinite(rank)) continue;
                if (liveHunter && !m.Hunt.Allows(seconds, s.ItemId,
                    HuntChance(m.Appetite, fatigue, s.DistanceSquared(pos)), false, api.World.Rand)) continue;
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
        var previousScore = m.Score;
        m.Score = selected > 0 ? shortlist[0].Score : 0;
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
        else if (!resting && wolf && best == null && m.Appetite > .35 && packs.TryGetValue(pack, out var report)
            && report.Reporter != id && !NearFall(report.Target)
            && rays > 0 && report.Origin.SquareDistanceTo(pos.XYZ) < 24 * 24 && report.Target.DistanceSquared(pos) > 4)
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
                var pig = animal.Code!.Path.StartsWith("pig-", StringComparison.Ordinal) || animal.Code.Path.StartsWith("boar-", StringComparison.Ordinal);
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
            && m.Attempts < 3 && last.DistanceSquared(pos) < 180 * 180
            && (last.Kind != SourceKind.LivePrey || available && m.Hunt.Allows(seconds, last.ItemId,
                HuntChance(m.Appetite, fatigue, last.DistanceSquared(pos)), false, api.World.Rand)))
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
            m.State = resting ? "Rest" : "Idle"; m.Last = null; m.Target = null;
            return;
        }
        var fleeing = target.Kind == SourceKind.Fire || response == ScentResponse.Avoid;
        // Juvenile predators investigate carrion from a little distance. Letting them
        // path directly into the source makes their stock locomotion repeatedly restart
        // against the carcass or bait and looks like running in place.
        var investigateDistanceSquared = StopsShortForJuvenile(animal.Code!, response, target.Kind) ? 9d : 4d;
        // Follow a moving human scent to a stand-off distance. Native seek
        // and melee own the actual closing movement. Leave a wider exit band
        // so small steps by either party cannot keep restarting the path.
        if (HasWolfTasks(animal) && target.Kind is SourceKind.Carrier or SourceKind.Blood
            && tracked.GetValueOrDefault(target.ItemId) is EntityPlayer)
        {
            var watching = m.Target is { } priorScent && priorScent.ItemId == target.ItemId
                && m.State is "Watch" or "Investigate" or "GroundSniff" or "AirSniff";
            investigateDistanceSquared = watching ? 25 : 16;
        }
        var hunting = target.Kind == SourceKind.LivePrey && response != ScentResponse.Avoid
            && tracked.GetValueOrDefault(target.ItemId) is EntityAgent quarry && CanHuntNow(animal, seconds, quarry);
        if (target.Kind == SourceKind.LivePrey && !hunting) { CancelMove(id); return; }
        // A prone player can have a narrow selection box. Walk into bite range
        // instead of stopping at the two-block scent investigation distance.
        var approachBody = target.Kind == SourceKind.PlayerCorpse && !StopsShortForJuvenile(animal.Code!, response, target.Kind)
            && tracked.ContainsKey(target.ItemId);
        var close = hunting || approachBody ? Contact(animal, tracked[target.ItemId], false) : target.DistanceSquared(pos) <= investigateDistanceSquared;
        var urgentPrey = hunting && (target.DistanceSquared(pos) <= 64
            || m.Appetite >= .5 && target.DistanceSquared(pos) <= 144);
        var ground = target.Kind is SourceKind.Trail or SourceKind.Blood or SourceKind.Bait or SourceKind.Search;
        var switching = m.Target is { } old && (old.Kind != target.Kind || old.ItemId != target.ItemId
            || old.Owner != target.Owner || Math.Abs(old.X - target.X) + Math.Abs(old.Z - target.Z) > 5);
        var stronger = switching && score > previousScore + .18;
        if (moves.TryGetValue(id, out var chase))
        {
            if (hunting && !close && m.Target is { Kind: SourceKind.LivePrey } priorTarget && priorTarget.ItemId == target.ItemId
                && Math.Abs(priorTarget.X-target.X)+Math.Abs(priorTarget.Z-target.Z) >= 1.5 && chase.Redirect(target))
            {
                m.Target = target;
                return;
            }
            if (!(switching && (stronger || fleeing || urgentPrey || target.Kind == SourceKind.Search) || close && !fleeing)) return;
            CancelMove(id);
        }
        m.Target = target;
        m.Score = score;
        if (close && !fleeing)
        {
            m.Failures = 0;
            m.State = "Investigate";
            if (target.Kind == SourceKind.LivePrey && tracked.GetValueOrDefault(target.ItemId) is EntityAgent prey)
            {
                QueueBite(animal, prey, seconds);
                return;
            }
            if (target.Kind == SourceKind.Trail) visited[id] = (target.Owner!, target.Created);
            if (target.Kind == SourceKind.Search) m.Attempts++;
            if (target.Kind == SourceKind.Bait && TryFeed(animal, target, m, seconds)) return;
            if (IsCarrion(target.Kind))
            {
                if (TryFeedNearCarcass(animal, target, m, seconds)) return;
                if (m.Investigated is { } previousInvestigation && SameInvestigation(previousInvestigation, target) && seconds < m.InvestigationUntil)
                { m.State = "Watch"; return; }
                m.Investigated = target;
                m.InvestigationUntil = seconds + 18;
            }
            if (seconds >= m.NextSniff) Sniff(animal, m, true, seconds);
            return;
        }
        if (!urgentPrey && !fleeing && seconds >= m.NextSniff && !stronger)
        {
            Sniff(animal, m, ground, seconds);
            return;
        }
        if (!urgentPrey && !stronger && !fleeing && animalCooldowns.TryGetValue(id, out var trigger)
            && !ScentModel.CooldownReady(seconds, trigger, ScentModel.DefaultAnimalCooldownSeconds))
        { m.State = "Alert"; return; }
        if (starts <= 0) return;
        starts--;
        if (!StartMove(animal, target, response, seconds, approach: hunting || approachBody)) return;
        if (target.Kind == SourceKind.Search) m.Attempts++;
        m.State = fleeing ? "Flee" : response == ScentResponse.Curious ? "Investigate" : target.Kind == SourceKind.Search ? "Search" : m.Shared ? "PackHunt" : "Track";
        animalCooldowns[id] = seconds;
    }

    internal static bool StopsShortForJuvenile(AssetLocation code, ScentResponse response, SourceKind kind)
        => response == ScentResponse.Curious && code.Path.Contains("-baby-")
            && (code.Path.StartsWith("wolf-", StringComparison.Ordinal) || code.Path.StartsWith("hyena-", StringComparison.Ordinal))
            && (IsCarrion(kind) || kind == SourceKind.Bait);

    internal static bool IsCarrion(SourceKind kind) => kind is SourceKind.Carcass or SourceKind.GroundCarcass or SourceKind.PlayerCorpse;

    private static bool SameInvestigation(Source a, Source b)
        => a.Kind == b.Kind && a.ItemId == b.ItemId && a.Owner == b.Owner
            && Math.Abs(a.X - b.X) < .25 && Math.Abs(a.Y - b.Y) < .25 && Math.Abs(a.Z - b.Z) < .25;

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
        m.Investigated = null;
        m.InvestigationUntil = 0;
        PoseMeal(animal, m, source, seconds);
        return true;
    }

    private bool TryFeedNearCarcass(EntityAgent animal, Source carcass, Mind m, double seconds)
    {
        if (m.Appetite <= Full || seconds < m.NextBite) return false;
        if (TryConsumeCarcassBody(animal, carcass, m, seconds)
            || TryConsumeCarcassItem(animal, carcass, m, seconds)) return true;
        Source? nearest = null;
        var nearestDistance = double.PositiveInfinity;
        foreach (var source in sources.Where(s => s.Kind == SourceKind.Bait && s.Dimension == carcass.Dimension))
        {
                var cx = source.X - carcass.X;
                var cy = source.Y - carcass.Y;
                var cz = source.Z - carcass.Z;
                if (source.Kind != SourceKind.Bait || source.ItemId == 0 && source.Slot < 0
                    || cx * cx + cy * cy + cz * cz > 9
                    || source.DistanceSquared(animal.Pos) > 4
                    || !HasNearbyFood(source)) continue;
                var distance = source.DistanceSquared(animal.Pos);
                if (distance >= nearestDistance) continue;
                nearest = source;
                nearestDistance = distance;
        }
        return nearest is { } food && TryFeed(animal, food, m, seconds);
    }

    private bool HasNearbyFood(Source source)
    {
        if (source.ItemId != 0)
            return api.World.GetEntityById(source.ItemId) is EntityItem { Alive: true, OnGround: true } item
                && Edible(item.Itemstack);
        var pos = new BlockPos((int)Math.Floor(source.X), (int)Math.Floor(source.Y), (int)Math.Floor(source.Z), source.Dimension);
        return api.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityGroundStorage storage
            && source.Slot < storage.Inventory.Count && Edible(storage.Inventory[source.Slot].Itemstack);
    }

    internal static bool Edible(ItemStack? stack) => stack is { StackSize: > 0 } && TryClassify(stack, out var kind)
        && kind is ScentKind.RawMeat or ScentKind.RawFish or ScentKind.Offal or ScentKind.Marrow;
}
