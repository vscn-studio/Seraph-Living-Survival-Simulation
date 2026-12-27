using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private const string Familiarity = "vsslssmodHumanFamiliarity", FamiliarAt = "vsslssmodHumanContact";
    private readonly record struct Gesture(bool Down, double Until, CollectibleObject? Item);
    private readonly Dictionary<long, Gesture> gestures = [];
    private readonly record struct Human(EntityPlayer Player, bool Torch, bool Wave, double Weapon, bool Acting, bool Bleeding, Source? GroundTorch);
    private readonly List<Human> people = [];
    private readonly record struct TorchCounter(double Until, double ReadyAt, Source? Ground);
    private readonly Dictionary<(long Animal, long Player), TorchCounter> torchCounters = [];

    internal static double DangerDistance(string? path)
    {
        if (string.IsNullOrEmpty(path)) return 1.25;
        if (path.Contains("wolf", StringComparison.OrdinalIgnoreCase)) return 2;
        if (path.Contains("bear", StringComparison.OrdinalIgnoreCase)) return 2;
        if (path.Contains("hyena", StringComparison.OrdinalIgnoreCase)) return 1.8;
        if (path.Contains("lion", StringComparison.OrdinalIgnoreCase) || path.Contains("tiger", StringComparison.OrdinalIgnoreCase)
            || path.Contains("leopard", StringComparison.OrdinalIgnoreCase) || path.Contains("jaguar", StringComparison.OrdinalIgnoreCase)
            || path.Contains("cougar", StringComparison.OrdinalIgnoreCase) || path.Contains("puma", StringComparison.OrdinalIgnoreCase)) return 1.8;
        if (path.Contains("boar", StringComparison.OrdinalIgnoreCase)) return 1.4;
        return 1.5;
    }

    internal static bool InsideTorchCounterRing(string? path, double distance)
        => double.IsFinite(distance) && distance >= 0 && distance <= Math.Min(2, DangerDistance(path));

    internal static bool HasAreaFireCover(string? action, SourceKind source)
        => action is ("Evade" or "Flee") && source is (SourceKind.Fire or SourceKind.Heat);

    internal static bool LitTorch(string? code) => code != null &&
        (code.StartsWith("torch-", StringComparison.Ordinal) || code.StartsWith("torchholder-", StringComparison.Ordinal))
        && (code.StartsWith("torchholder-", StringComparison.Ordinal) ? code.Contains("-filled-") : code.Contains("-lit-"));

    internal static double WeaponRisk(EnumTool? tool) => tool switch
    {
        EnumTool.Bow or EnumTool.Crossbow or EnumTool.Firearm or EnumTool.Javelin or EnumTool.Sling => 1.3,
        EnumTool.Spear or EnumTool.Pike or EnumTool.Halberd or EnumTool.Poleaxe or EnumTool.Polearm => 1.15,
        EnumTool.Sword or EnumTool.Axe or EnumTool.Mace or EnumTool.Club or EnumTool.Warhammer => 1,
        EnumTool.Knife or EnumTool.Hammer or EnumTool.Pickaxe or EnumTool.Scythe => .65,
        _ => 0
    };

    // Sample action edges between decisions. Holding attack, equipping a torch
    // mid-swing or striking with a sword beside an offhand torch is not a wave.
    private void ReadGestures(double now)
    {
        foreach (var player in api.World.AllOnlinePlayers)
        {
            if (player.Entity is not { } p || player.WorldData?.CurrentGameMode != EnumGameMode.Survival) continue;
            var id = p.EntityId;
            var item = player.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Collectible;
            var controls = p.ServerControls;
            var down = controls.LeftMouseDown || controls.HandUse == EnumHandInteract.HeldItemAttack;
            var previous = gestures.GetValueOrDefault(id);
            var until = previous.Item == item ? previous.Until : 0;
            if (down && !previous.Down && p.Alive && !p.WatchedAttributes.GetBool("downed"))
            {
                if (LitTorch(item?.Code?.Path)) until = now + 3;
                else if (WeaponRisk(item?.Tool) > 0) until = now + 1.6;
            }
            if (down || until > now) gestures[id] = new(down, until, item);
            else gestures.Remove(id);
        }
    }

    private void ReadHumans(double now)
    {
        people.Clear();
        foreach (var player in api.World.AllOnlinePlayers)
        {
            if (player.WorldData?.CurrentGameMode != EnumGameMode.Survival || player.Entity is not { Alive: true } p
                || p.WatchedAttributes.GetBool("downed")) continue;
            var right = player.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Collectible;
            var left = player.InventoryManager?.OffhandHotbarSlot?.Itemstack?.Collectible;
            var mainTorch = LitTorch(right?.Code?.Path);
            var gesture = gestures.GetValueOrDefault(p.EntityId);
            var swing = gesture.Item == right && gesture.Until > now;
            var risk = WeaponRisk(right?.Tool);
            var bleeding = p.WatchedAttributes.GetBool("isBleeding")
                || api.ModLoader.GetModSystem<SeraphModSystem>()?.Server?.HasClinicalBleeding(p) == true;
            var held = mainTorch || LitTorch(left?.Code?.Path);
            people.Add(new(p, held, mainTorch && swing, risk,
                risk > 0 && (swing || risk >= 1.15 && p.ServerControls.RightMouseDown), bleeding,
                held ? null : NearbyTorch(p)));
        }
    }

    // A full day of calm, visible contact builds familiarity. Only consecutive
    // observations count. Time spent unloaded can decay it but never adds to it.
    internal static double Learned(double previous, double absent, double contact)
        => Math.Clamp(previous - Math.Max(0, absent - 1) / (24 * 14) + Math.Clamp(contact, 0, .1) / 24, 0, 1);

    private static double Familiar(EntityAgent a, double hours)
        => Learned(a.Attributes.GetDouble(Familiarity), hours - a.Attributes.GetDouble(FamiliarAt, hours), 0);

    internal static (double Radius, bool Probe) TorchResponse(string path, ScentResponse response,
        double courage, double hunger, int allies, double familiar, bool waved, bool placed)
    {
        var packHunter = path.Contains("wolf") || path.Contains("hyena");
        var bear = path.Contains("bear") && response == ScentResponse.Aggressive;
        var baseRange = bear ? 3.25 : packHunter ? 8 : response == ScentResponse.Avoid ? 10 : 7;
        var pressure = response == ScentResponse.Aggressive ? hunger * .2 + Math.Min(2, allies) * .075 : 0;
        var radius = baseRange * (1.15 - courage * .3 - pressure) * (1 - .42 * familiar);
        if (placed) return (Math.Max(1.2, radius * .48), false);
        if (waved) return (radius + (bear ? 2 : 5), false);
        var probe = packHunter && response == ScentResponse.Aggressive && hunger > Full
            && (hunger >= .8 && courage >= .4 || allies > 0 && courage + allies * .2 > .55);
        return (Math.Max(bear ? 1.5 : 3.5, radius), probe);
    }

    internal static double ArmedRange(ScentResponse response, bool bear, double weapon, bool acting,
        bool facing, bool rushing, bool sneaking, double courage, double hunger)
    {
        if (weapon <= 0 || response == ScentResponse.Ignore) return 0;
        // A carried tool alone does not turn off predator combat.
        if (response == ScentResponse.Aggressive && (!facing || !acting && !rushing)) return 0;
        var alarm = weapon * (facing ? 1 : .55) * (acting ? 1.6 : rushing ? 1.3 : sneaking ? .45 : .8);
        var resolve = courage + (response == ScentResponse.Aggressive ? hunger * .35 + (bear ? .6 : .18) : 0);
        return Math.Clamp((alarm - .7 * resolve) * (response == ScentResponse.Avoid ? 10 :
            response == ScentResponse.Curious ? 7 : 4), 0, 16);
    }

    private int NearbyAllies(EntityAgent animal)
    {
        if (animal.HerdId <= 0 || !families.TryGetValue(FamilyKey(animal), out var family)) return 0;
        var count = 0;
        foreach (var other in family.Members)
        {
            if (other != animal && other.State == EnumEntityState.Active && WildAnimal(other)
                && other.Pos.Dimension == animal.Pos.Dimension && other.Pos.SquareDistanceTo(animal.Pos) <= 16 * 16
                && !recovering.Contains(other.EntityId) && !Young(other.Code.Path) && ++count == 2) break;
        }
        return count;
    }

    private void CheckHumans(EntityAgent a, Mind m, ScentResponse response, double now, double hours, ref Alert alert)
    {
        var p = a.Pos;
        var familiar = Familiar(a, hours);
        var calm = false;
        var alarmed = m.ReactionUntil > now || AnimalBleeding(a);
        var hostileReaction = false;
        foreach (var person in people)
        {
            var other = person.Player;
            var q = other.Pos;
            if (p.Dimension != q.Dimension || p.SquareDistanceTo(q) > 16 * 16 || threatRays <= 0) continue;
            threatRays--;
            var d = Math.Sqrt(p.SquareDistanceTo(q));
            var aggressiveAdult = response == ScentResponse.Aggressive && mealGuards.ContainsKey(a.EntityId) && !Young(a.Code.Path);
            var hostile = HostileToPlayer(api.World.Config?.GetString("creatureHostility"), false);
            var danger = DangerDistance(a.Code.Path);
            var areaFire = HasAreaFireCover(alert.Action, alert.Source.Kind) || aggressiveAdult && AreaFireCovers(a, other);
            var ground = alert.Source.Kind == SourceKind.GroundTorch ? alert.Source : person.GroundTorch;
            var exposed = !areaFire && !person.Torch && ground == null;
            // Blood or proximity must not redirect a counterattack to a bystander.
            if (exposed && Countering(a.EntityId, now) && !FacingAttacker(m, other, now)) continue;

            // Blood can be smelled without a sightline, but never overrides fire cover.
            if (aggressiveAdult && hostile && person.Bleeding && exposed)
            {
                SetHumanReaction(a, m, other, now, 12);
                alert = default;
                hostileReaction = true;
                continue;
            }

            if (!ClearPath(api.World.BlockAccessor, Eyes(a), q.XYZ.Add(0, Math.Max(.6, other.LocalEyePos.Y * .8), 0))) continue;

            // Task selection and repeated samples must neither spend nor extend
            // the counterattack. A dodge spends it on the same frame as a hit.
            if (aggressiveAdult && !areaFire && (hostile || FacingAttacker(m, other, now))
                && InsideTorchCounterRing(a.Code.Path, d)
                && (person.Torch || ground is { } source && source.DistanceSquared(p) <= 4))
            {
                var key = (a.EntityId, other.EntityId);
                var counter = torchCounters.GetValueOrDefault(key);
                if (counter.ReadyAt <= now)
                {
                    // Native wolves can spend a second acquiring the task before
                    // the 900 ms wind-up. End the window early on the first strike.
                    const double window = 3;
                    counter = new(now + window, now + 18, ground);
                    if (!FacingAttacker(m, other, now))
                        SetHumanReaction(a, m, other, now, window);
                }
                // Staying inside the ring is still the same encounter.
                torchCounters[key] = counter with { Ground = ground, ReadyAt = Math.Max(counter.ReadyAt, now + 2.2) };
                if (counter.Until > now && m.Reaction?.ItemId == other.EntityId)
                {
                    QueueBite(a, other, now);
                    alert = default;
                    hostileReaction = true;
                    continue;
                }
            }

            // A freshly placed torch can precede its block-entity notification.
            if (aggressiveAdult && ground is { } torch && alert.Source.Kind != SourceKind.GroundTorch)
            {
                var radius = TorchResponse(a.Code.Path, response, m.Courage, m.Appetite, 0, familiar, false, true).Radius;
                var distance = Math.Sqrt(torch.DistanceSquared(p));
                if (distance <= radius)
                    alert.Consider(torch with { Range = radius }, "Flee", 4, distance);
            }

            var view = q.GetViewVector();
            var facing = (p.X - q.X) * view.X + (p.Z - q.Z) * view.Z > .55 * d;
            var rushing = other.ServerControls.Sprint && other.ServerControls.TriesToMove && facing;
            alarmed |= person.Acting || person.Wave || rushing;
            calm |= d >= 3 && !person.Acting && !person.Wave;
            var src = new Source(q.X, q.Y, q.Z, q.Dimension, SourceKind.HeldTorch, 0, ItemId: other.EntityId);
            if (person.Torch)
            {
                var allies = NearbyAllies(a);
                var (range, probe) = TorchResponse(a.Code.Path, response, m.Courage, m.Appetite, allies, familiar, person.Wave, false);
                var same = m.Alert.Source.ItemId == other.EntityId && m.Alert.Source.Kind == SourceKind.HeldTorch;
                var hold = response == ScentResponse.Aggressive && !person.Wave;
                var canProbe = probe && !rushing && m.ReactionUntil <= now && m.WithdrawUntil <= now
                    && !recovering.Contains(a.EntityId);
                if (d < range + (same && m.Alert.Action == "Flee" ? .65 : 0))
                    alert.Consider(src with { Range = range }, person.Wave ? "Startle" : "Flee", person.Wave ? 9 : 6, d);
                else if (hold && d < (m.ProbeAfter > now ? 16 : Math.Min(15, range + (same ? 6 : 5))))
                {
                    var advance = canProbe && d > range + 2.5 && (now >= m.ProbeAfter || same && m.Alert.Action == "Probe" && moves.ContainsKey(a.EntityId));
                    alert.Consider(src with { Range = range }, advance ? "Probe" : "Watch", 2, d);
                }
            }
            // A dangerous close approach starts pursuit immediately, even if the
            // player has nothing scented and the animal is well fed.
            if (aggressiveAdult && EligiblePlayer(other) && hostile && d <= danger && exposed)
            {
                SetHumanReaction(a, m, other, now, 12);
                alert = default;
                hostileReaction = true;
                continue;
            }

            // A close visible player can provoke a chase without carrying meat.
            // A confirmed hit takes priority over intimidation by the attacker's weapon.
            if (aggressiveAdult && EligiblePlayer(other) && hostile && d <= 8 && exposed
                && !a.Code.Path.StartsWith("bear-sun-", StringComparison.Ordinal)
                && !recovering.Contains(a.EntityId) && d <= 8 * other.Stats.GetBlended("animalSeekingRange")
                    * (other.Controls.Sneak && other.OnGround ? .6 : 1)
                && (m.ReactionUntil <= now || m.Reaction?.ItemId == other.EntityId))
            {
                if (m.ReactionUntil <= now) SetHumanReaction(a, m, other, now, 4);
                hostileReaction = true;
                if (m.ReactionUntil > now) continue;
            }
            var weaponRange = ArmedRange(response, a.Code.Path.Contains("bear"), person.Weapon, person.Acting,
                facing, rushing, other.ServerControls.Sneak, m.Courage, m.Appetite);
            if (d < weaponRange && !(response == ScentResponse.Aggressive && FacingAttacker(m, other, now)))
                alert.Consider(src with { Kind = SourceKind.Weapon, Range = weaponRange }, "Flee", 7, d);
        }
        if (hostileReaction && m.ReactionUntil > now && m.Reaction is { } current
            && tracked.GetValueOrDefault(current.ItemId) is EntityPlayer target
            && (m.ProvokedUntil > now || !target.WatchedAttributes.GetBool("isBleeding")
                || !HasAreaFireCover(alert.Action, alert.Source.Kind)))
            alert = default;
        if (calm && !alarmed)
        {
            var delta = now - m.ContactAt <= 2.5 && m.ContactAt > 0 ? hours - m.ContactHours : 0;
            a.Attributes.SetDouble(Familiarity, Learned(familiar, 0, delta));
            a.Attributes.SetDouble(FamiliarAt, hours);
            m.ContactAt = now;
            m.ContactHours = hours;
        }
        else m.ContactAt = 0;
    }

    private void SetHumanReaction(EntityAgent animal, Mind mind, EntityPlayer player, double now, double duration)
    {
        if (Countering(animal.EntityId, now)) return;
        if (mind.Reaction?.ItemId != player.EntityId || mind.ReactionUntil <= now)
        {
            ResetHead(animal.EntityId);
            Drop(animal.EntityId);
            CancelMove(animal.EntityId);
        }
        mind.Reaction = new(player.Pos.X, player.Pos.Y, player.Pos.Z, player.Pos.Dimension, SourceKind.Carrier,
            18, Owner: player.PlayerUID, ItemId: player.EntityId);
        mind.ReactionUntil = now + duration;
        mind.ProvokedUntil = 0;
        mind.Retry = mind.WithdrawUntil = 0;
        mind.Last = null;
        mind.Target = mind.Reaction;
        mind.State = "Alert";
        mind.Alert = default;
        mind.AlertUntil = 0;
        disengaged.Remove(animal.EntityId);
        pendingBites.Remove(animal.EntityId);
        if (animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is { } manager
            && manager.ActiveTasksBySlot[0] is AiTaskFleeEntity) manager.StopTask(0);
    }

    private record struct Alert(Source Source, string? Action, int Priority, double Distance)
    {
        internal void Consider(Source source, string action, int priority, double distance)
        {
            if (priority > Priority || priority == Priority && distance < Distance)
                this = new(source, action, priority, distance);
        }
    }

    private bool Alarmed(long id, double now) => minds.TryGetValue(id, out var mind)
        && mind.Alert.Action != null && mind.AlertUntil > now;

    private void Assess(EntityAgent a, double now, Source[] fires)
    {
        var id = a.EntityId;
        if (!minds.TryGetValue(id, out var m)) minds[id] = m = new Mind(id);
        var response = ProfileFor(a).Response;
        var hours = api.World.Calendar.TotalHours;
        var alert = default(Alert);
        m.Appetite = Appetite(a, hours);
        CheckGround(a, m, response, hours, ref alert);
        foreach (var fire in fires)
        {
            if (fire.Dimension != a.Pos.Dimension || fire.DistanceSquared(a.Pos) > 31 * 31 || threatRays <= 0) continue;
            var wind = api.World.BlockAccessor.GetWindSpeedAt(a.Pos.AsBlockPos);
            var radius = DetectionRadius(fire, a.Pos, response, wind.X, wind.Z, m.Appetite, m.Courage);
            // Familiarity reduces fear of light, never the radiant core.
            radius = Math.Max(2.5, radius * (1 - .25 * Familiar(a, hours)));
            var distance = Math.Sqrt(fire.DistanceSquared(a.Pos));
            if (distance > radius) continue;
            threatRays--;
            if (ClearPath(api.World.BlockAccessor, Eyes(a), new Vec3d(fire.X, fire.Y + a.Pos.InternalY - a.Pos.Y + .65, fire.Z)))
                alert.Consider(fire with { Range = radius }, "Flee", 8, distance);
        }
        CheckHumans(a, m, response, now, hours, ref alert);

        var prior = m.Alert;
        if (alert.Action == null && prior.Action == null) return;
        // Finish a short escape through the clear edge of the plume. A probe
        // ends as soon as the torch goes out or its holder steps behind cover.
        if (alert.Action == null && prior.Action is "Evade" or "Startle" && moves.ContainsKey(id)
            && prior.Source.Dimension == a.Pos.Dimension && m.AlertUntil > now) return;
        if (prior.Action != alert.Action || prior.Source.Kind != alert.Source.Kind
            || prior.Source.ItemId != alert.Source.ItemId || prior.Source.Dimension != alert.Source.Dimension)
        {
            CancelMove(id);
            m.Retry = m.Failures = 0;
            m.Target = m.Last = null;
            m.Score = 0;
        }
        m.Alert = alert;
        m.AlertUntil = now + 2.2;
        if (alert.Action == null) { m.State = "Idle"; return; }
        if (alert.Action is "Flee" or "Startle") m.ProbeAfter = now + (alert.Action == "Startle" ? 12 : 6);
        if (m.Eating || m.Pose != null) ResetHead(id);
        if (carried.ContainsKey(id)) Drop(id);
        pendingBites.Remove(id);
        m.Shared = false;
        m.Target = alert.Source;
        m.Score = alert.Priority;
        m.State = alert.Action;
    }

    private void RespondToThreat(EntityAgent a, Mind m, double now, ref int starts)
    {
        var id = a.EntityId;
        var alert = m.Alert;
        var source = alert.Source;
        if (source.Dimension != a.Pos.Dimension || moves.ContainsKey(id)) return;
        var ai = a.GetBehavior<EntityBehaviorTaskAI>();
        if (ai?.PathTraverser == null || ai.TaskManager.ActiveTasksBySlot[0] is { } task && !Movement.Ambient(task)) return;
        if (alert.Action == "Watch")
        {
            if (mealGuards.ContainsKey(id) && ai.TaskManager.ActiveTasksBySlot[0] is AiTaskWander) ai.TaskManager.StopTask(0);
            return;
        }
        if (starts <= 0 || m.Retry > now) return;
        starts--;
        if (alert.Action == "Probe")
        {
            var fraction = Math.Min(2.5, alert.Distance - source.Range - 1) / alert.Distance;
            var p = a.Pos;
            var step = new Source(p.X + (source.X - p.X) * fraction, p.Y + (source.Y - p.Y) * fraction,
                p.Z + (source.Z - p.Z) * fraction, p.Dimension, SourceKind.Search, 2.5);
            if (StartMove(a, step, ScentResponse.Curious, now, approach: true)) m.ProbeAfter = now + 9;
            return;
        }
        if (alert.Action == "Evade")
        {
            if (EscapePoint(a, alert) is { } exit)
            {
                StartMove(a, exit, ScentResponse.Curious, now, approach: true, escape: true);
                return;
            }
            if (source.Kind == SourceKind.Smoke)
            {
                var wind = api.World.BlockAccessor.GetWindSpeedAt(a.Pos.AsBlockPos);
                source = source with { X = source.X + wind.X, Z = source.Z + wind.Z };
            }
        }
        // The stock flee path requests 1.5 times the avoidance radius plus two.
        // Keep a startled animal close enough to reassess after the flare.
        if (alert.Action == "Startle") source = source with { Range = Math.Min(8, source.Range * .72) };
        StartMove(a, source, ScentResponse.Avoid, now, escape: true);
    }
}
