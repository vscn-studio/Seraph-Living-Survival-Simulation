using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, double> disengaged = [], lastStrike = [];
    private readonly HashSet<long> recovering = [];
    private readonly Dictionary<long, (long Victim, double Due, bool Territorial)> pendingBites = [];

    internal static bool ReadyToHunt(double appetite, double fatigue, bool resting)
        => appetite > Full && double.IsFinite(appetite) && fatigue < (resting ? .55 : .92);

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

    private bool PermitAttack(EntityAgent a, Entity? victim, double now, bool contact)
    {
        if (victim is not { Alive: true } || victim == a || victim.Pos.Dimension != a.Pos.Dimension
            || Busy(a, now) || pendingBites.ContainsKey(a.EntityId)
            || contact && lastStrike.GetValueOrDefault(a.EntityId, -10) + 2.2 > now) return false;
        if (victim is EntityPlayer player)
        {
            if (player.WatchedAttributes.GetBool("downed") || player.Player?.WorldData?.CurrentGameMode != EnumGameMode.Survival)
                return false;
        }
        else if (victim is EntityAgent other
            && (!WildAnimal(other) || SpeciesKey(a.Code.Path) == SpeciesKey(other.Code.Path))) return false;
        var defending = minds.TryGetValue(a.EntityId, out var m) && m.ReactionUntil > now
            && m.Reaction?.ItemId == victim.EntityId;
        return (defending || CanHuntNow(a, now)) && (!contact || Contact(a, victim));
    }

    // Revalidate the target on the native impact frame, including gates closed during wind-up.
    private static bool BeforeNativeBite(AiTaskMeleeAttack __instance)
    {
        var a = __instance.entity;
        if (current is not { } owner || a.World != owner.api.World || !owner.mealGuards.ContainsKey(a.EntityId)
            || !WildAnimal(a) || __instance.GetType() != typeof(AiTaskMeleeAttack)) return true;
        var now = a.World.ElapsedMilliseconds / 1000d;
        if (!owner.PermitAttack(a, __instance.TargetEntity, now, true)) return false;
        owner.lastStrike[a.EntityId] = now;
        return true;
    }

    // Stock melee owns its prey. Use a delayed bite only for missing prey matches,
    // species without melee tasks and limited territorial encounters.
    private void QueueBite(EntityAgent a, EntityAgent victim, double now, bool territorial = false)
    {
        if (victim is EntityPlayer || !WildAnimal(victim) || !CanHuntNow(a, now)
            || lastStrike.GetValueOrDefault(a.EntityId, -10) + 2.2 > now || pendingBites.ContainsKey(a.EntityId)
            || !Contact(a, victim, false)) return;
        var tasks = a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (tasks?.ActiveTasksBySlot.Any(t => t is AiTaskMeleeAttack or AiTaskFleeEntity) == true) return;
        if (!territorial && tasks?.AllTasks.Any(t => t is AiTaskMeleeAttack) == true
            && (!wolfManagers.ContainsKey(a.EntityId) || victim.Code.Domain == "game" && SpeciesKey(victim.Code.Path)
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
                || tracked.GetValueOrDefault(bite.Victim) is not EntityAgent b || !WildAnimal(b)
                || !CanHuntNow(a, now) || !Contact(a, b) || b.GetBehavior<EntityBehaviorHealth>() is not { } health
                || a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot.Any(t => t is AiTaskMeleeAttack or AiTaskFleeEntity) == true)
                continue;
            if (bite.Territorial)
            {
                if (b.WatchedAttributes.GetString("vsslssmodConflictDecision") != "fight" || health.Health <= 3) continue;
                Disengage(a, now);
                Disengage(b, now);
            }
            else if (!PermitAttack(a, b, now, true)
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
