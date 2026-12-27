using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, double> disengaged = [], lastStrike = [];
    private readonly HashSet<long> recovering = [];
    private readonly Dictionary<long, (long Victim, double Due, bool Territorial)> pendingBites = [];

    internal static bool ReadyToHunt(double appetite, double fatigue, bool resting)
        => appetite > Full && double.IsFinite(appetite) && (resting ? fatigue <= .52 : fatigue < .88);

    internal static bool CanRetaliate(bool aggressive, bool recovering, bool alive, bool downed, bool inReach)
        => aggressive && !recovering && alive && !downed && inReach;

    internal static bool CanAttackTarget(bool aggressivePlayer, bool retaliating, bool huntingReady)
        => aggressivePlayer || retaliating || huntingReady;

    private static bool HasWolfTasks(EntityAgent animal)
        => animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is { } manager && VerifiedWolf(animal.Code, manager);

    internal static bool HostileToPlayer(string? hostility, bool provoked)
        => hostility != "off" && (hostility != "passive" || provoked);

    private static bool EligiblePlayer(EntityPlayer player)
        => player.Alive && !player.WatchedAttributes.GetBool("downed")
            && player.Player is IServerPlayer sp && sp.ConnectionState == EnumClientState.Playing
            && sp.WorldData?.CurrentGameMode == EnumGameMode.Survival;

    private static bool FacingAttacker(Mind mind, EntityPlayer player, double now)
        => mind.ProvokedUntil > now && mind.Reaction?.ItemId == player.EntityId;

    private bool PursuingPlayer(EntityAgent a, EntityPlayer player, double now)
        => minds.TryGetValue(a.EntityId, out var mind) && mind.ReactionUntil > now
            && mind.Reaction?.ItemId == player.EntityId && ProfileFor(a).Response == ScentResponse.Aggressive
            && !Alarmed(a.EntityId, now) && EligiblePlayer(player) && player.Pos.Dimension == a.Pos.Dimension;

    internal static bool AttackGeometry(double dx, double dz, double dy, double yaw, double width, bool facing)
    {
        var d2 = dx * dx + dz * dz;
        var reach = Math.Clamp(width + .65, 1.1, 2.4);
        return d2 <= reach * reach && Math.Abs(dy) <= 1.15
            && (!facing || d2 < .09 || dx * Math.Sin(yaw) + dz * Math.Cos(yaw) >= .5 * Math.Sqrt(d2));
    }

    private static bool Contact(EntityAgent a, Entity b, bool facing = true)
    {
        if (a.Pos.Dimension != b.Pos.Dimension || a.SelectionBox == null || b.SelectionBox == null) return false;
        var y = a.Pos.InternalY + a.SelectionBox.Y2 * .55;
        var ty = b.Pos.InternalY + b.SelectionBox.Y2 * .55;
        if (!AttackGeometry(b.Pos.X - a.Pos.X, b.Pos.Z - a.Pos.Z, ty - y, a.Pos.Yaw,
                (a.SelectionBox.XSize + b.SelectionBox.XSize) * .5, facing)) return false;
        return ClearPath(a.World.BlockAccessor, new Vec3d(a.Pos.X, y, a.Pos.Z),
            new Vec3d(b.Pos.X, ty, b.Pos.Z), collision: true);
    }

    private bool Busy(EntityAgent a, double now)
        => carried.ContainsKey(a.EntityId) || disengaged.GetValueOrDefault(a.EntityId) > now
            || Alarmed(a.EntityId, now)
            || minds.TryGetValue(a.EntityId, out var m) && (m.Eating || m.InspectUntil > now || m.WithdrawUntil > now);

    private bool CanHuntNow(EntityAgent a, double now)
        => WildAnimal(a) && a.State == EnumEntityState.Active && !Young(a.Code.Path) && !Busy(a, now)
            && ReadyToHunt(Appetite(a, api.World.Calendar.TotalHours),
                a.WatchedAttributes.GetDouble("vsslssmodFatigue"), recovering.Contains(a.EntityId));

    private bool AreaFireCovers(EntityAgent animal, EntityPlayer player)
    {
        foreach (var fire in sources)
        {
            if (fire.Kind == SourceKind.Fire && fire.Dimension == player.Pos.Dimension
                && fire.DistanceSquared(player.Pos) <= fire.Range * fire.Range
                && fire.DistanceSquared(animal.Pos) <= fire.Range * fire.Range) return true;
        }
        return false;
    }

    // Also catch torches placed since the last hazard sample.
    private Source? NearbyTorch(EntityPlayer player)
    {
        var center = player.Pos.AsBlockPos;
        var at = center.Copy();
        Source? nearest = null;
        var best = 4d;
        for (var dx = -2; dx <= 2; dx++)
        for (var dz = -2; dz <= 2; dz++)
        {
            at.Set(center.X + dx, center.Y, center.Z + dz);
            var tx = at.X + .5 - player.Pos.X;
            var tz = at.Z + .5 - player.Pos.Z;
            var d2 = tx * tx + tz * tz;
            if (d2 > best || !LitTorch(api.World.BlockAccessor.GetBlock(at).Code?.Path)) continue;
            nearest = new(at.X + .5, at.Y + .5, at.Z + .5, at.dimension, SourceKind.GroundTorch, 0);
            best = d2;
        }
        return nearest;
    }

    private bool PermitAttack(EntityAgent a, Entity? victim, double now, bool contact, bool impact = false)
    {
        if (victim is not { Alive: true } || victim == a || victim.Pos.Dimension != a.Pos.Dimension) return false;
        var defending = minds.TryGetValue(a.EntityId, out var m) && m.ReactionUntil > now
            && m.Reaction?.ItemId == victim.EntityId;
        if (victim is EntityPlayer player)
        {
            if (!EligiblePlayer(player)) return false;
            if (ProfileFor(a).Response == ScentResponse.Aggressive && !Young(a.Code.Path))
            {
                if (Alarmed(a.EntityId, now) || AreaFireCovers(a, player)
                    || !HostileToPlayer(api.World.Config?.GetString("creatureHostility"),
                        defending && FacingAttacker(m!, player, now))) return false;
                // Native melee checks its own species-specific reach and facing.
                if (contact && !Contact(a, player)) return false;
                var inventory = player.Player.InventoryManager;
                var held = LitTorch(inventory?.ActiveHotbarSlot?.Itemstack?.Collectible?.Code?.Path)
                    || LitTorch(inventory?.OffhandHotbarSlot?.Itemstack?.Collectible?.Code?.Path);
                var key = (a.EntityId, player.EntityId);
                var counter = torchCounters.GetValueOrDefault(key);
                var ground = held ? null : NearbyTorch(player);
                // A wall holder detected by CheckGround may be above foot level.
                if (!held && ground == null && counter.Ground is { } seen && seen.Dimension == player.Pos.Dimension
                    && seen.DistanceSquared(player.Pos) <= 4
                    && LitTorch(api.World.BlockAccessor.GetBlock(new BlockPos((int)seen.X, (int)seen.Y,
                        (int)seen.Z, seen.Dimension)).Code?.Path)) ground = seen;
                if (!held && ground == null) return true;
                if (!defending || counter.Until <= now
                    || !InsideTorchCounterRing(a.Code.Path, Math.Sqrt(a.Pos.SquareDistanceTo(player.Pos)))
                    || ground is { } torch && torch.DistanceSquared(a.Pos) > 4) return false;
                if (impact) torchCounters[key] = counter with { Until = 0 };
                return true;
            }
        }
        else if (victim is EntityAgent other
            && (!WildAnimal(other) || SpeciesKey(a.Code.Path) == SpeciesKey(other.Code.Path))) return false;
        if (pendingBites.ContainsKey(a.EntityId)
            || contact && lastStrike.GetValueOrDefault(a.EntityId, -10) + 2.2 > now) return false;
        return (defending || CanHuntNow(a, now)) && (!contact || Contact(a, victim));
    }

    // Revalidate the target on the native impact frame, including gates closed during wind-up.
    private static bool BeforeNativeBite(AiTaskMeleeAttack __instance)
    {
        var a = __instance.entity;
        if (current is not { } owner || a.World != owner.api.World || !owner.mealGuards.ContainsKey(a.EntityId)
            || !WildAnimal(a) || __instance.GetType() != typeof(AiTaskMeleeAttack)) return true;
        var now = a.World.ElapsedMilliseconds / 1000d;
        if (__instance.TargetEntity is EntityPlayer player && owner.ProfileFor(a).Response == ScentResponse.Aggressive)
            return owner.PermitAttack(a, player, now, contact: false, impact: true);
        if (!owner.PermitAttack(a, __instance.TargetEntity, now, true)) return false;
        owner.lastStrike[a.EntityId] = now;
        return true;
    }

    // Stock melee owns its prey. Use a delayed bite only for missing prey matches,
    // species without melee tasks and limited territorial encounters.
    private void QueueBite(EntityAgent a, EntityAgent victim, double now, bool territorial = false)
    {
        var retaliating = victim is EntityPlayer && minds.TryGetValue(a.EntityId, out var mind)
            && mind.ReactionUntil > now && mind.Reaction?.ItemId == victim.EntityId;
        if (victim is not EntityPlayer && !WildAnimal(victim) || !retaliating && !CanHuntNow(a, now)
            || lastStrike.GetValueOrDefault(a.EntityId, -10) + 2.2 > now || pendingBites.ContainsKey(a.EntityId)
            || !Contact(a, victim, false)) return;
        var tasks = a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (!retaliating && tasks?.ActiveTasksBySlot.Any(t => t is AiTaskMeleeAttack or AiTaskFleeEntity) == true) return;
        if (!territorial && tasks?.AllTasks.Any(t => t is AiTaskMeleeAttack) == true
            && (victim is EntityPlayer || !HasWolfTasks(a) || victim.Code.Domain == "game" && SpeciesKey(victim.Code.Path)
                is "chicken" or "hare" or "deer" or "goat" or "gazelle" or "raccoon")) return;
        Face(a, At(victim));
        pendingBites[a.EntityId] = (victim.EntityId, now + .55, territorial);
        PlayEcologyAnimation(a, "attack-withwindup");
    }

    private void ResolveBites(double now)
    {
        if (pendingBites.Count == 0) return;
        foreach (var (id, bite) in pendingBites.ToArray())
        {
            if (now < bite.Due) continue;
            pendingBites.Remove(id);
            if (now - bite.Due > .45 || tracked.GetValueOrDefault(id) is not EntityAgent a
                || tracked.GetValueOrDefault(bite.Victim) is not EntityAgent b
                || b is not EntityPlayer && !WildAnimal(b)
                || !CanHuntNow(a, now) && !(b is EntityPlayer && minds.GetValueOrDefault(id)?.Reaction is { } reaction
                    && reaction.ItemId == b.EntityId && minds[id].ReactionUntil > now)
                || !Contact(a, b) || b is not EntityPlayer && b.GetBehavior<EntityBehaviorHealth>() is not { }
                || a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot.Any(t => t is AiTaskMeleeAttack or AiTaskFleeEntity) == true
                    && !(minds.GetValueOrDefault(id)?.ProvokedUntil > now))
                continue;
            if (bite.Territorial)
            {
                if (b.WatchedAttributes.GetString("vsslssmodConflictDecision") != "fight"
                    || b.GetBehavior<EntityBehaviorHealth>() is not { } health || health.Health <= 3) continue;
                Disengage(a, now);
                Disengage(b, now);
            }
            else if (!PermitAttack(a, b, now, true, impact: true)
                || !ScentModel.CanHunt(a.Code.Path, b.Code.Path) && minds.GetValueOrDefault(id)?.Reaction?.ItemId != b.EntityId) continue;
            lastStrike[id] = now;
            b.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, Type = EnumDamageType.SlashingAttack,
                SourceEntity = a, CauseEntity = a, DamageTier = 1, KnockbackStrength = .25f },
                bite.Territorial ? .8f : Math.Clamp((a.Properties?.Weight ?? 30) / 50f, .6f, 3.2f));
        }
    }

    private void Disengage(EntityAgent a, double seconds)
    {
        var id = a.EntityId;
        disengaged[id] = seconds + 12;
        pendingBites.Remove(id);
        if (minds.TryGetValue(id, out var mind))
        {
            mind.Reaction = mind.Last = mind.Target = null;
            mind.ReactionUntil = mind.Retry = 0;
        }
        CancelMove(id);
        if (mealGuards.TryGetValue(id, out var guard)) guard.Recheck();
    }

    private void RefreshHuntLimits(double now)
    {
        foreach (var pair in torchCounters.Where(p => p.Value.ReadyAt <= now).ToArray())
            torchCounters.Remove(pair.Key);
        PrepareHazards();
        ReadHumans(now);
        var fires = sources.Where(s => s.Kind == SourceKind.Fire).ToArray();
        // Assess performs the shared fire, torch, heat, smoke and human threat
        // pass. Its shared ray budget bounds block and smoke queries.
        var count = Math.Min(animals.Count, 160);
        for (var i = 0; i < count; i++)
        {
            var a = animals[(cursor + i) % animals.Count];
            try { Assess(a, now, fires); }
            catch (Exception ex) { WarnSource(ex); }
            if (mealGuards.TryGetValue(a.EntityId, out var guard)) guard.Recheck();
        }
    }
}
