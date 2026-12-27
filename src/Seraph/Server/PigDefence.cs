using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    // A herd alarm sets aggressiveondamage on unwounded neighbours too. Record
    // only a successful direct hit on this pig, including a projectile's owner.
    private static void PigHurt(EntityAgent __instance, DamageSource __0, bool __result)
    {
        if (__result && Current is { } server && __instance.World == server.api.World
            && server.pigManagers.TryGetValue(__instance.EntityId, out var guard)
            && __0 is { Type: not EnumDamageType.Heal, TicksPerDuration: <= 1 }
            && __0.GetCauseEntity() is EntityPlayer player)
            guard.HurtBy(player);
    }

    // ScentCoordinator owns the compatibility reaction for animals whose mod
    // does not provide a usable hurt or retaliation task. PigDefence remains
    // the native pig-specific guard and is deliberately kept separate.
    private static void WildlifeHurt(EntityAgent __instance, DamageSource __0, float __1, bool __result)
    {
        if (!__result || Current is not { } server || __instance.World != server.api.World
            || !Biological(__instance) || !WildAnimal(__instance)
            || __1 <= 0 || __0 is not { Type: not EnumDamageType.Heal, TicksPerDuration: <= 1 }
            || __0.Source == EnumDamageSource.Internal || __0.Duration > TimeSpan.Zero
            || __0.GetCauseEntity() is not EntityAgent cause || cause == __instance) return;
        server.StartBurst(__instance);
        if (server.pigManagers.ContainsKey(__instance.EntityId) && cause is EntityPlayer) return;
        server.ReactToAnimalDamage(__instance, __0);
    }

    // One defensive rush at a time with spaced melee strikes while the same
    // threat remains in reach. No edits to task definitions or damage values.
    internal sealed class PigDefence : IDisposable
    {
        private readonly EntityAgent pig;
        private readonly Dictionary<long, PigDefence> guards;
        internal AiTaskManager Manager { get; }
        private readonly AiTaskFleeEntity? retreat;
        private long? attacker, opponent;
        private long provokedUntil, chargeUntil, resetAfter, separatedAt = -1, nextDefence;
        private IAiTask? charge, strike;
        private EntityPlayer? threat;
        private Entity? young;
        private double originX, originZ;
        private long Now => pig.World.ElapsedMilliseconds;
        internal bool Withdrawing => opponent.HasValue && charge == null && strike == null;
        internal bool Charging => charge != null;
        internal bool Striking => strike != null;
        internal bool ProtectingYoung => Charging && young != null;
        internal double Cooldown => Math.Max(0, resetAfter - Now) / 1000d;

        internal static bool Supported(EntityAgent a) => a.Code is { Domain: "game" } code
            && (code.Path.StartsWith("pig-", StringComparison.Ordinal) || code.Path.StartsWith("boar-", StringComparison.Ordinal))
            && (code.Path.Contains("-adult-") || code.Path.Contains("-elder-"));

        private bool Wild => pig.Alive && pig.MountedOn == null && pig.WatchedAttributes.GetInt("generation") == 0
            && !pig.WatchedAttributes.GetBool("tamed") && string.IsNullOrEmpty(pig.WatchedAttributes.GetString("ownerUid"));

        internal PigDefence(EntityAgent animal, AiTaskManager manager, Dictionary<long, PigDefence> all)
        {
            guards = all;
            pig = animal;
            Manager = manager;
            retreat = manager.AllTasks.OfType<AiTaskFleeEntity>().FirstOrDefault(t =>
                t.GetType() == typeof(AiTaskFleeEntity) && t.Slot == 0 && t.WhenInEmotionStates == null
                && t.Priority == 1.32f);
            manager.OnShouldExecuteTask += Allow;
            manager.OnExecuteTask += AllowForced;
            manager.OnTaskStarted += Started;
            manager.OnTaskStopped += Stopped;
        }

        internal void HurtBy(EntityPlayer player)
        {
            if (!Wild || charge != null || strike != null) return;
            if (opponent.HasValue && opponent != player.EntityId) opponent = null;
            attacker = player.EntityId;
            provokedUntil = Now + 6000;
        }

        // Match only stock tasks. The engine can change NowSeekRange during
        // retaliation, so it is not a reliable way to identify a task.
        private static EntityPlayer? Target(IAiTask task) =>
            task.Slot == 0 && (task.GetType() == typeof(AiTaskSeekEntity) || task.GetType() == typeof(AiTaskMeleeAttack))
                ? ((AiTaskBaseTargetable)task).TargetEntity as EntityPlayer : null;

        private bool ThreatensYoung(EntityPlayer player)
        {
            if (young is EntityAgent { Alive: true } child && NearYoung(child, player)) return true;
            young = pig.World.GetNearestEntity(player.Pos.XYZ, 4, 4,
                e => e is EntityAgent { Alive: true } baby && NearYoung(baby, player));
            return young != null;
        }

        private bool NearYoung(EntityAgent baby, EntityPlayer player) =>
            !baby.ShouldDespawn && baby.Code is { Domain: "game" } code
            && (code.Path.StartsWith("pig-", StringComparison.Ordinal) || code.Path.StartsWith("boar-", StringComparison.Ordinal))
            && code.Path.Contains("-baby-") && baby.HerdId == pig.HerdId && pig.HerdId > 0
            && baby.Pos.Dimension == pig.Pos.Dimension && baby.Pos.SquareDistanceTo(pig.Pos) <= 8 * 8
            && baby.Pos.SquareDistanceTo(player.Pos) <= 4 * 4;

        private bool AllowForced(IAiTask task, IAiTask? previous) => Allow(task);

        internal bool Allow(IAiTask task)
        {
            if (Target(task) is not { } player || !Wild) return true;
            if (!player.Alive || player.Pos.Dimension != pig.Pos.Dimension || strike != null) return false;
            var distance = pig.Pos.SquareDistanceTo(player.Pos);
            var melee = task is AiTaskMeleeAttack;
            var now = Now;
            if (charge != null || now < chargeUntil)
                return melee && opponent == player.EntityId && now < chargeUntil && distance <= 2.5 * 2.5;
            if (now < nextDefence) return false;
            if (attacker.HasValue && now < provokedUntil)
                return attacker == player.EntityId && distance <= (melee ? 2.5 * 2.5 : 8 * 8);
            if (opponent.HasValue)
                return melee && opponent == player.EntityId && distance <= 2.5 * 2.5;
            // Proximity alone is a reason to flee. A trapped animal can still
            // defend itself at contact without pursuing a retreating player.
            if (melee) return pig.CollidedHorizontally && distance <= 1.5 * 1.5;
            return task is AiTaskSeekEntity { WhenInEmotionStates: ["aggressivearoundentities"] }
                && distance <= 6 * 6 && ThreatensYoung(player);
        }

        internal void Started(IAiTask task)
        {
            if (Target(task) is not { } player || !Wild) return;
            // Native Notify("seekEntity") skips both pre-execution callbacks.
            if (!Allow(task))
            {
                if (Manager.ActiveTasksBySlot[task.Slot] == task) Manager.StopTask(task.Slot);
                return;
            }
            var now = Now;
            // A single defensive display covers nearby members of this herd.
            // Broadcast only when an encounter starts, never on every AI tick.
            if (!opponent.HasValue && pig.HerdId > 0)
                foreach (var guard in guards.Values)
                {
                    var peer = guard.pig;
                    if (guard == this || guard.opponent.HasValue || peer.HerdId != pig.HerdId
                        || peer.Pos.Dimension != pig.Pos.Dimension || peer.Pos.SquareDistanceTo(pig.Pos) > 16 * 16
                        || !guard.Wild) continue;
                    guard.LockEncounter(player.EntityId, now);
                }
            LockEncounter(player.EntityId, now);
            threat = player;
            nextDefence = now + 4000;
            if (task is AiTaskMeleeAttack)
            {
                strike = task;
                chargeUntil = 0;
            }
            else
            {
                charge = task;
                var retaliation = attacker == player.EntityId && now < provokedUntil;
                if (retaliation) young = null;
                chargeUntil = now + (retaliation ? 4000 : 2500);
                originX = pig.Pos.X; originZ = pig.Pos.Z;
            }
            attacker = null;
        }

        private void LockEncounter(long playerId, long now)
        {
            opponent = playerId;
            separatedAt = -1;
            resetAfter = now + 20000;
        }

        internal void Stopped(IAiTask task)
        {
            if (task != charge && task != strike) return;
            // When melee takes over, the manager stops the seek task first.
            // Leave only a short handoff for that same target, never a new rush.
            if (task == charge) chargeUntil = Math.Min(chargeUntil, Now + 800);
            young = null;
            charge = strike = null;
            if (Wild && threat is { Alive: true } player && player.Pos.Dimension == pig.Pos.Dimension
                && pig.Pos.SquareDistanceTo(player.Pos) < 12 * 12)
                retreat?.InstaFleeFrom(player);
            threat = null;
        }

        internal void Tick(List<EntityPos> players)
        {
            if (!Wild) return;
            // An already active seek can predate the subscription on late loads.
            if (Manager.ActiveTasksBySlot[0] is { } running && running != charge && running != strike
                && Target(running) != null) Started(running);
            if (!opponent.HasValue) return;
            var now = Now;
            if (charge != null)
            {
                var dx = pig.Pos.X - originX; var dz = pig.Pos.Z - originZ;
                if (now >= chargeUntil || dx*dx + dz*dz > 8*8 || threat is not { Alive: true } player
                    || player.Pos.Dimension != pig.Pos.Dimension || pig.Pos.SquareDistanceTo(player.Pos) > 9*9
                    || Target(charge) != player || young != null && !ThreatensYoung(player))
                {
                    chargeUntil = 0;
                    if (Manager.ActiveTasksBySlot[charge.Slot] == charge) Manager.StopTask(charge.Slot);
                    else Stopped(charge);
                }
                return;
            }
            if (strike != null) return;
            foreach (var pos in players)
                if (pos.Dimension == pig.Pos.Dimension && pig.Pos.SquareDistanceTo(pos) < 16 * 16)
                { separatedAt = -1; return; }
            if (separatedAt < 0) separatedAt = now;
            if (now >= resetAfter && now - separatedAt >= 5000)
            {
                opponent = null;
                young = null;
                chargeUntil = 0;
            }
        }

        public void Dispose()
        {
            Manager.OnShouldExecuteTask -= Allow;
            Manager.OnExecuteTask -= AllowForced;
            Manager.OnTaskStarted -= Started;
            Manager.OnTaskStopped -= Stopped;
        }
    }
}
