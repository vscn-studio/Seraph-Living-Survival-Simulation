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
    private readonly record struct Human(EntityPlayer Player, bool Torch, bool Wave, double Weapon, bool Acting);
    private readonly List<Human> people = [];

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
            people.Add(new(p, mainTorch || LitTorch(left?.Code?.Path), mainTorch && swing, risk,
                risk > 0 && (swing || risk >= 1.15 && p.ServerControls.RightMouseDown)));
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
        foreach (var person in people)
        {
            var other = person.Player;
            var q = other.Pos;
            if (p.Dimension != q.Dimension || p.SquareDistanceTo(q) > 16 * 16 || threatRays <= 0) continue;
            threatRays--;
            if (!ClearPath(api.World.BlockAccessor, Eyes(a), q.XYZ.Add(0, Math.Max(.6, other.LocalEyePos.Y * .8), 0))) continue;
            var d = Math.Sqrt(p.SquareDistanceTo(q));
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
                    && WolfPackCooldown(a, other, (long)(now * 1000)) == 0 && !recovering.Contains(a.EntityId);
                if (d < range + (same && m.Alert.Action == "Flee" ? .65 : 0))
                    alert.Consider(src with { Range = range }, person.Wave ? "Startle" : "Flee", person.Wave ? 9 : 6, d);
                else if (hold && d < (m.ProbeAfter > now ? 16 : Math.Min(15, range + (same ? 6 : 5))))
                {
                    var advance = canProbe && d > range + 2.5 && (now >= m.ProbeAfter || same && m.Alert.Action == "Probe" && moves.ContainsKey(a.EntityId));
                    alert.Consider(src with { Range = range }, advance ? "Probe" : "Watch", 2, d);
                }
            }
            var weaponRange = ArmedRange(response, a.Code.Path.Contains("bear"), person.Weapon, person.Acting,
                facing, rushing, other.ServerControls.Sneak, m.Courage, m.Appetite);
            if (d < weaponRange)
                alert.Consider(src with { Kind = SourceKind.Weapon, Range = weaponRange }, "Flee", 7, d);
        }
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
        CheckHumans(a, m, response, now, hours, ref alert);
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
