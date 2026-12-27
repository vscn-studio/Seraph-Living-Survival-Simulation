using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, long> carried = [];
    private sealed class Haul(double start, EntityAgent wolf, bool drag)
    {
        internal readonly double Started = start;
        internal readonly bool Drag = drag;
        internal double X = wolf.Pos.X, Z = wolf.Pos.Z, LastMotion = start;
        internal double BlockedSince;
    }
    private readonly Dictionary<long, Haul> hauls = [];
    private const string Dragging = "vsslssmodDragging";
    private const string RetryHaulAt = "vsslssmodRetryHaulAt";
    private readonly Dictionary<AssetLocation, double> carcassMass = [];

    // animalWeight is a condition fraction, not a mass in kg. Do not turn a
    // half-eaten elk into a carryable rabbit or switch grips halfway home.
    internal static bool NeedsDragging(double kg, double wolfKg) =>
        !double.IsFinite(kg) || kg <= 0 || kg > Math.Clamp(wolfKg * .2, 3, 15);

    private double BodyMass(Entity body)
    {
        if (body is not EntityItem item) return body.Properties?.Weight ?? 0;
        var stack = item.Itemstack;
        var declared = stack.Attributes.GetDecimal("weightKg", 0);
        if (declared > 0) return declared;
        var code = stack.Collectible.Code;
        if (carcassMass.TryGetValue(code, out var mass)) return mass;
        var species = SpeciesKey(code.Path);
        if (species.StartsWith("dead")) species = species[4..];
        var juvenile = Young(code.Path);
        var match = api.World.EntityTypes.FirstOrDefault(t => t?.Code != null && SpeciesKey(t.Code.Path) == species
            && Young(t.Code.Path) == juvenile && t.Weight > 0);
        return carcassMass[code] = match?.Weight ?? 0;
    }

    internal static double PullLength(double separation, double displacement)
        => Math.Max(0, Math.Min(separation - 1.22, Math.Min(.45, displacement * 1.2)));

    // Pull along the ground, with slack. Never snap the load across a wall,
    // a cliff edge, a missing chunk or a step too high for the carcass.
    private bool DragAlongGround(EntityAgent wolf, Entity body, Haul haul, double now)
    {
        var p = wolf.Pos;
        var b = body.Pos;
        var dx = p.X - b.X; var dz = p.Z - b.Z;
        var distance = Math.Sqrt(dx*dx + dz*dz);
        if (distance > 2.6 || Math.Abs(p.Y - b.Y) > 1.6) return false;
        var mx = p.X - haul.X; var mz = p.Z - haul.Z;
        var pull = PullLength(distance, Math.Sqrt(mx*mx + mz*mz));
        if (Math.Abs(mx) + Math.Abs(mz) > .002) haul.LastMotion = now;
        haul.X = p.X; haul.Z = p.Z;
        if (now - haul.LastMotion > 6) return false;
        if (pull <= 0) return true;
        var x = b.X + dx/distance*pull; var z = b.Z + dz/distance*pull;
        var blocks = api.World.BlockAccessor;
        var site = new BlockPos((int)Math.Floor(x), (int)Math.Floor(b.Y + .58), (int)Math.Floor(z), b.Dimension);
        if (blocks.GetChunkAtBlockPos(site) == null) return false;
        var floor = double.NegativeInfinity;
        for (int n = 0; n < 3; n++, site.Y--)
        {
            var block = blocks.GetBlock(site);
            if (block.IsLiquid()) return false;
            if (block.GetCollisionBoxes(blocks, site) is not { } boxes) continue;
            foreach (var box in boxes)
                if (x-site.X >= box.X1 && x-site.X <= box.X2 && z-site.Z >= box.Z1 && z-site.Z <= box.Z2)
                    floor = Math.Max(floor, site.Y + box.Y2);
            if (double.IsFinite(floor)) break;
        }
        if (Math.Abs(floor - b.Y) > .61 || body.CollisionBox is not { } bounds ||
            api.World.CollisionTester.IsColliding(blocks, bounds, new Vec3d(x, floor + p.InternalY - p.Y + .005, z), false))
        {
            if (haul.BlockedSince == 0) haul.BlockedSince = now;
            return now - haul.BlockedSince < .75;
        }
        haul.BlockedSince = 0;
        b.SetPos(x, floor + p.InternalY - p.Y, z);
        b.Motion.Set(0,0,0);
        b.Yaw = (float)Math.Atan2(dx,dz);
        body.PositionBeforeFalling.Set(b.X, b.InternalY, b.Z);
        return true;
    }

    private readonly List<Entity> availableBodies = [];
    private const string Delivered = "vsslssmodDelivered";

    internal static bool AvailableCorpse(Entity e)
    {
        var attrs = e.WatchedAttributes;
        if (e.ShouldDespawn || attrs.GetBool(CarcassConsumedKey) || attrs.GetBool("vsslssmodCarried")) return false;
        if (DeadPlayerCorpse(e))
            return e.Alive && !attrs.GetBool("dragged") && !attrs.GetBool("carried")
                && !attrs.GetBool("deadstowed") && !attrs.GetBool("deadhanging") && !attrs.GetBool("deaddying");
        return e is EntityAgent { Alive: false } a && Biological(a)
            && a.GetBehavior<EntityBehaviorHarvestable>() is { IsHarvested: false }
            || e is EntityItem { Alive: true, OnGround: true, Itemstack.StackSize: 1 } item && IsCarcassStack(item.Itemstack);
    }

    private static void ClearCarrier(Entity body)
    {
        body.WatchedAttributes.SetBool(Dragging, false);
        body.WatchedAttributes.SetLong("vsslssmodCarriedBy", 0);
        body.WatchedAttributes.SetBool("vsslssmodCarried", false);
    }

    private void Drop(long carrier)
    {
        if (!carried.Remove(carrier, out var id)) return;
        hauls.Remove(carrier);
        if (tracked.TryGetValue(id, out var body))
        {
            ClearCarrier(body);
            // Per-body cooldown applies to every pack, including after a handoff.
            body.WatchedAttributes.SetDouble(RetryHaulAt, api.World.Calendar.TotalHours + .5);
        }
        if (orders.TryGetValue(carrier, out var order) && order.Action is "Carry" or "Drag") orders.Remove(carrier);
        CancelMove(carrier);
    }

    private void MoveCarcasses(double now)
    {
        if (carried.Count == 0) return;
        foreach (var (id, item) in carried.ToArray())
        {
            if (tracked.GetValueOrDefault(id) is not EntityAgent wolf || !WildAnimal(wolf) || wolf.Swimming
                || wolf.State != EnumEntityState.Active || !families.TryGetValue(FamilyKey(wolf), out var family)
                || family.Den == null || family.Leader != wolf || !hauls.TryGetValue(id, out var haul) || now - haul.Started > 90
                || tracked.GetValueOrDefault(item) is not { ShouldDespawn: false } body
                || body.Pos.Dimension != wolf.Pos.Dimension || body.Pos.SquareDistanceTo(wolf.Pos) > 25
                || body is EntityItem stack && (!stack.Alive || !IsCarcassStack(stack.Itemstack))
                || body is EntityAgent animal && (animal.Alive || animal.GetBehavior<EntityBehaviorHarvestable>()?.IsHarvested != false)
                || Alarmed(id, now) || disengaged.GetValueOrDefault(id) > now)
            { Drop(id); continue; }
            if (haul.Drag)
            {
                if (!DragAlongGround(wolf, body, haul, now)) Drop(id);
                continue;
            }
            var p = wolf.Pos;
            // Carrying follows the jaw/body axis. Head look offsets are a
            // presentation detail and made the server position swing sideways.
            var yaw = p.Yaw;
            var mouth = new Vec3d(p.X + Math.Sin(yaw) * .94, p.InternalY + .58, p.Z + Math.Cos(yaw) * .94);
            if (body is EntityAgent) mouth.Y = p.InternalY + .40;
            if (!ClearPath(api.World.BlockAccessor, p.XYZ.Add(0, .6, 0), mouth, collision: true))
                mouth.Set(p.X, p.InternalY + .5, p.Z);
            body.Pos.SetPos(mouth.X, mouth.Y, mouth.Z);
            body.Pos.Motion.Set(0, 0, 0);
            body.Pos.Yaw = p.Yaw;
            body.PositionBeforeFalling.Set(mouth);
        }
    }

    private void UpdateCarriers(double seconds)
    {
        availableBodies.Clear();
        foreach (var s in sources)
            if (s.ItemId != 0 && IsCarrion(s.Kind) && s.Kind != SourceKind.PlayerCorpse && tracked.TryGetValue(s.ItemId, out var e)
                && AvailableCorpse(e)) availableBodies.Add(e);
        foreach (var family in families.Values)
        {
            if (!IsWolf(family) || family.Leader is not { } leader || family.Den is not { } den) continue;
            var id = leader.EntityId;
            var home = new Source(den.X + .5, den.Y, den.Z + .5, den.dimension, SourceKind.Search, 8);
            if (carried.TryGetValue(id, out var item))
            {
                if (tracked.GetValueOrDefault(item) is not { } body || recovering.Contains(id)
                    || minds.TryGetValue(id, out var state) && state.Failures >= 2)
                { Drop(id); continue; }
                if (home.DistanceSquared(leader.Pos) > 4 || !ClearPath(api.World.BlockAccessor,
                    leader.Pos.XYZ.Add(0, .6, 0), new Vec3d(home.X, den.InternalY + .6, home.Z), collision: true))
                { orders[id] = (hauls[id].Drag ? "Drag" : "Carry", home); continue; }
                if (home.DistanceSquared(body.Pos) > 16) { Drop(id); continue; }
                Drop(id);
                body.WatchedAttributes.SetBool(Delivered, true);
                body.WatchedAttributes.SetInt("vsslssmodDenX", den.X);
                body.WatchedAttributes.SetInt("vsslssmodDenZ", den.Z);
                body.WatchedAttributes.SetDouble("vsslssmodDeliveredAt", api.World.Calendar.TotalHours);
                availableBodies.Add(body);
            }
            Entity? nearest = null;
            var distance = 144d;
            foreach (var candidate in availableBodies)
            {
                if (candidate.Pos.Dimension != den.dimension || !AvailableCorpse(candidate)) continue;
                if (home.DistanceSquared(candidate.Pos) <= 16)
                {
                    DirectMeal(family, candidate, seconds);
                    nearest = null;
                    break;
                }
                var d = candidate.Pos.SquareDistanceTo(leader.Pos);
                if (d >= distance || candidate.WatchedAttributes.GetBool(Delivered)
                    || candidate.WatchedAttributes.GetDouble(RetryHaulAt) > api.World.Calendar.TotalHours ||
                    api.World.Claims?.Get(candidate.Pos.AsBlockPos)?.Length > 0) continue;
                distance = d;
                nearest = candidate;
            }
            if (nearest == null || family.Young == 0 || Busy(leader, seconds) || recovering.Contains(id)
                || minds.TryGetValue(id, out var mind) && (mind.ReactionUntil > seconds || mind.Retry > seconds)) continue;
            if (!Contact(leader, nearest, false))
            {
                orders[id] = ("Retrieve", At(nearest, nearest is EntityItem ? SourceKind.GroundCarcass : SourceKind.Carcass));
                continue;
            }
            CancelMove(id);
            carried[id] = nearest.EntityId;
            var drag = NeedsDragging(BodyMass(nearest), leader.Properties?.Weight ?? 76);
            hauls[id] = new Haul(seconds, leader, drag);
            nearest.WatchedAttributes.SetBool(Dragging, drag);
            nearest.WatchedAttributes.SetLong("vsslssmodCarriedBy", id);
            nearest.WatchedAttributes.SetBool("vsslssmodCarried", true);
            orders[id] = (drag ? "Drag" : "Carry", home);
            if (mealGuards.TryGetValue(id, out var guard)) guard.Recheck();
        }
    }

    private void DirectMeal(Family family, Entity body, double now)
    {
        var goal = At(body, body is EntityItem ? SourceKind.GroundCarcass : SourceKind.Carcass);
        foreach (var a in family.Members)
        {
            var id = a.EntityId;
            if (Busy(a, now) || goal.DistanceSquared(a.Pos) > 48 * 48 || Appetite(a, api.World.Calendar.TotalHours) <= Full) continue;
            if (Young(a.Code.Path) && a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is { } tasks
                && tasks.ActiveTasksBySlot[0]?.GetType() == typeof(AiTaskStayCloseToEntity)) tasks.StopTask(0);
            orders[id] = ("DenFeed", goal);
        }
    }

    private void TakeDenPortion(EntityAgent a, Entity body, Source goal, Mind mind, double now)
    {
        if (now < mind.NextBite || !AvailableCorpse(body) || mind.Appetite <= Full) return;
        if (body is EntityItem) TryConsumeCarcassItem(a, goal, mind, now);
        else TryConsumeCarcassBody(a, goal, mind, now);
        if (!mind.Eating) return;
        a.WatchedAttributes.SetBool("vsslssmodDenFeeding", true);
        a.WatchedAttributes.SetDouble("vsslssmodDenFeedAnimAt", now);
        if (Young(a.Code.Path)) a.WatchedAttributes.SetBool("vsslssmodDenFed", true);
    }
}
