using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Seraph.Core.Framework;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, WolfDefence> wolfManagers = [];
    private readonly Dictionary<(int Dimension, long Herd), (long PlayerId, long Until)> wolfPackCooldowns = [];

    private static (int Dimension, long Herd)? WolfPackKey(EntityAgent wolf)
        => wolf.HerdId > 0 ? (wolf.Pos.Dimension, wolf.HerdId) : null;

    private void RecordWolfPackStrike(EntityAgent wolf, EntityPlayer player, long now)
    {
        if (WolfPackKey(wolf) is { } key) wolfPackCooldowns[key] = (player.EntityId, now + 26000);
    }

    private long WolfPackCooldown(EntityAgent wolf, EntityPlayer player, long now)
    {
        if (WolfPackKey(wolf) is not { } key || !wolfPackCooldowns.TryGetValue(key, out var state)
            || state.PlayerId != player.EntityId || now >= state.Until) return 0;
        return state.Until;
    }

    private void ReapWolfPackCooldowns(long now)
    {
        foreach (var key in wolfPackCooldowns.Where(pair => pair.Value.Until <= now).Select(pair => pair.Key).ToArray())
            wolfPackCooldowns.Remove(key);
    }

    internal static bool WolfPackMayStartAttack(long now, long until) => now >= until;

    private void WatchWolf(EntityAgent wolf)
    {
        var manager = wolf.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (wolfManagers.TryGetValue(wolf.EntityId, out var old) && old.Manager == manager) return;
        ReleaseWolf(wolf.EntityId);
        if (manager != null && VerifiedWolf(wolf.Code, manager))
            wolfManagers[wolf.EntityId] = new WolfDefence(this, wolf, manager);
    }

    private void ReleaseWolf(long id)
    {
        if (wolfManagers.Remove(id, out var guard)) guard.Dispose();
    }

    internal static bool WolfCanTargetPlayer(bool wild, bool playerTarget, long now, long blockedUntil,
        bool strikeSpent) => wild && playerTarget && now >= blockedUntil && !strikeSpent;

    internal sealed class WolfDefence : IDisposable
    {
        private readonly ScentCoordinator owner;
        private readonly EntityAgent wolf;
        private readonly AiTaskManager manager;
        private EntityPlayer? target;
        private IAiTask? strike;
        private long chaseUntil;
        private long blockedUntil;
        private long nextEncounter;
        private long forcedFleeUntil;
        private long nextFlee;

        internal AiTaskManager Manager => manager;
        private long Now => wolf.World.ElapsedMilliseconds;
        private bool Wild => WildAnimal(wolf) && wolf.Code is { Domain: "game" } code
            && (code.Path == "wolf-eurasian-adult-male" || code.Path == "wolf-eurasian-adult-female");

        internal WolfDefence(ScentCoordinator owner, EntityAgent wolf, AiTaskManager manager)
        {
            this.owner = owner;
            this.wolf = wolf;
            this.manager = manager;
            manager.OnShouldExecuteTask += Allow;
            manager.OnExecuteTask += AllowForced;
            manager.OnTaskStarted += Started;
            manager.OnTaskStopped += Stopped;
        }

        private static EntityPlayer? PlayerTarget(IAiTask task)
        {
            if (task.GetType() != typeof(AiTaskSeekEntity) && task.GetType() != typeof(AiTaskMeleeAttack)) return null;
            return (task as AiTaskBaseTargetable)?.TargetEntity as EntityPlayer;
        }

        private bool AllowForced(IAiTask task, IAiTask? previous) => Allow(task);

        private bool Allow(IAiTask task)
        {
            if (PlayerTarget(task) is not { } player) return true;
            if (!WolfCanTargetPlayer(Wild, true, Now, blockedUntil, false)
                || !player.Alive || player.Pos.Dimension != wolf.Pos.Dimension) return false;
            if (Now < blockedUntil || Now < forcedFleeUntil) return false;
            if (strike != null) return task == strike;
            if (!WolfPackMayStartAttack(Now, owner.WolfPackCooldown(wolf, player, Now))) return false;
            if (task is AiTaskMeleeAttack)
                return (target == null || target == player) && Now >= nextEncounter;
            if (task is AiTaskSeekEntity)
                return (target == null || target == player) && (chaseUntil == 0 || Now <= chaseUntil)
                    && Now >= nextEncounter;
            return true;
        }

        private void Started(IAiTask task)
        {
            if (PlayerTarget(task) is not { } player || !Wild) return;
            if (!Allow(task))
            {
                if (manager.ActiveTasksBySlot[task.Slot] == task) manager.StopTask(task.Slot);
                return;
            }
            if (target == null)
            {
                target = player;
                chaseUntil = Now + 6500;
            }
            if (task is AiTaskMeleeAttack)
            {
                strike = task;
                nextEncounter = Now + 18000;
                owner.RecordWolfPackStrike(wolf, player, Now);
            }
        }

        private void Stopped(IAiTask task)
        {
            if (task != strike) return;
            strike = null;
            if (!Wild || target is not { Alive: true } player || player.Pos.Dimension != wolf.Pos.Dimension)
            { target = null; chaseUntil = 0; return; }
            blockedUntil = Now + 22000;
            forcedFleeUntil = Now + 7000;
            nextEncounter = blockedUntil;
            if (manager.ActiveTasksBySlot[0] is AiTaskSeekEntity seek && PlayerTarget(seek) == player)
                manager.StopTask(0);
            nextFlee = Now;
        }

        internal void Tick(double seconds)
        {
            if (!Wild) return;
            if (target is { Alive: true } packTarget && playerTaskBlocked(packTarget))
            {
                if (manager.ActiveTasksBySlot[0] is AiTaskSeekEntity seek && PlayerTarget(seek) == packTarget)
                    manager.StopTask(0);
                target = null;
                chaseUntil = 0;
                nextEncounter = Math.Max(nextEncounter, owner.WolfPackCooldown(wolf, packTarget, Now));
            }
            if (target is { Alive: true } player && player.Pos.Dimension == wolf.Pos.Dimension
                && Now >= nextFlee && Now < forcedFleeUntil)
            {
                nextFlee = forcedFleeUntil + 1;
                if (manager.ActiveTasksBySlot[0] is { } active && active is not Movement)
                    manager.StopTask(0);
                var source = new Source(player.Pos.X, player.Pos.Y, player.Pos.Z, player.Pos.Dimension,
                    SourceKind.Search, 14);
                if (owner.minds.TryGetValue(wolf.EntityId, out var mind))
                {
                    mind.WithdrawUntil = blockedUntil / 1000d;
                    mind.State = "Withdraw";
                    mind.Target = source;
                }
                owner.StartMove(wolf, source, ScentResponse.Avoid, seconds);
            }

            bool playerTaskBlocked(EntityPlayer player)
                => strike == null && owner.WolfPackCooldown(wolf, player, Now) > Now;

            if (Now >= blockedUntil && (target is not { Alive: true } threat
                    || threat.Pos.Dimension != wolf.Pos.Dimension || wolf.Pos.SquareDistanceTo(threat.Pos) > 18 * 18))
            {
                target = null;
                strike = null;
                chaseUntil = 0;
            }
            if (target is { Alive: true } current && Now >= chaseUntil && strike == null)
            {
                if (manager.ActiveTasksBySlot[0] is AiTaskSeekEntity seek && PlayerTarget(seek) == current)
                    manager.StopTask(0);
                target = null;
                chaseUntil = 0;
                nextEncounter = Math.Max(nextEncounter, Now + 9000);
            }
        }

        public void Dispose()
        {
            manager.OnShouldExecuteTask -= Allow;
            manager.OnExecuteTask -= AllowForced;
            manager.OnTaskStarted -= Started;
            manager.OnTaskStopped -= Stopped;
        }
    }
}
