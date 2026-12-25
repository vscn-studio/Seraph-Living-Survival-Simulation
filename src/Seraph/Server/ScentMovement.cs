using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, Movement> moves = [];

    internal static bool VerifiedWolf(AssetLocation code, AiTaskManager manager)
        => code.Domain == "game" && code.Path is "wolf-eurasian-adult-male" or "wolf-eurasian-adult-female"
            && manager.AllTasks.Any(t => t.GetType() == typeof(AiTaskSeekEntity) && t.Slot == 0)
            && manager.AllTasks.Any(t => t.GetType() == typeof(AiTaskWander) && t.Slot == 0);

    private bool StartMove(EntityAgent animal, Source target, ScentResponse response, double seconds)
    {
        var flee = target.Kind == SourceKind.Fire || response == ScentResponse.Avoid;
        if (!flee && target.DistanceSquared(animal.Pos) <= 4) return false;
        if (moves.ContainsKey(animal.EntityId) || animal.GetBehavior<EntityBehaviorTaskAI>() is not { PathTraverser: not null } ai)
            return false;
        var manager = ai.TaskManager;
        var active = manager.ActiveTasksBySlot[0];
        if (active != null && !Movement.Ambient(active)) return false;
        if (active is null && ai.PathTraverser.Active) return false;
        var position = new Vec3d(target.X, target.Y + animal.Pos.InternalY - animal.Pos.Y, target.Z);
        var radius = target.Range;
        if (flee && minds.TryGetValue(animal.EntityId, out var mind))
            radius = DetectionRadius(target, animal.Pos, response, mind.Wx, mind.Wz, mind.Appetite, mind.Courage);
        var move = new Movement(animal, manager, ai.PathTraverser, position, flee,
            response == ScentResponse.Aggressive, seconds, VerifiedWolf(animal.Code, manager), (float)radius, target.Kind == SourceKind.Downed);
        if (!move.Begin())
        {
            if (move.Failed) Penalize(animal.EntityId, seconds);
            return false;
        }
        moves[animal.EntityId] = move;
        return true;
    }

    private void ReapMoves(double seconds)
    {
        if (moves.Count == 0) return;
        foreach (var (id, move) in moves.ToArray())
        {
            if (!move.Expired(seconds) && api.World.LoadedEntities.ContainsKey(id)) continue;
            if (move.Failed) Penalize(id, seconds);
            move.Detach();
            moves.Remove(id);
        }
    }

    private void ReleaseMoves()
    {
        foreach (var move in moves.Values) move.Detach();
        moves.Clear();
        AiTaskRegistry.TaskCodes.Remove(typeof(Movement));
    }

    // Only verified wolves receive this task. Other creatures lend their existing
    // traverser for a short trip and retain their full task list and attack rules.
    internal sealed class Movement(EntityAgent animal, AiTaskManager manager, PathTraverserBase path,
        Vec3d point, bool flee, bool hunter, double started, bool native, float radius = 12, bool inspect = false) : IAiTask
    {
        private bool done, running;
        internal bool Failed { get; private set; }
        internal bool Native => native;
        public string Id => "vsslssmod-scent";
        public int Slot => 0;
        public float Priority => flee ? 1.55f : 1.36f;
        public float PriorityForCancel => Priority;
        public string ProfilerName { get; set; } = "vsslssmod-scent";

        internal static bool Ambient(IAiTask task) => task.GetType() == typeof(AiTaskIdle)
            || task.GetType() == typeof(AiTaskWander) || task.GetType() == typeof(AiTaskLookAround)
            || task.GetType() == typeof(AiTaskWanderR) || task.GetType() == typeof(AiTaskIdleR)
            || task.GetType() == typeof(AiTaskLookAroundR);

        internal bool Begin()
        {
            if (native)
            {
                AiTaskRegistry.TaskCodes.TryAdd(typeof(Movement), Id);
                manager.AddTask(this);
                return true;
            }
            if (manager.ActiveTasksBySlot[Slot] != null) manager.StopTask(Slot);
            StartExecute();
            if (done) return false;
            manager.OnShouldExecuteTask += Allow;
            manager.OnTaskStarted += Yield;
            return true;
        }

        private bool Allow(IAiTask task)
        {
            if (done || task.Slot != Slot) return true;
            if (Ambient(task)) return false;
            FinishExecute(true);
            return true;
        }

        private void Yield(IAiTask task)
        {
            // Forced tasks can bypass OnShouldExecuteTask. Their path is already live.
            if (task.Slot == Slot) { running = false; done = true; }
        }

        internal bool Expired(double now) => done || !animal.Alive || animal.State != EnumEntityState.Active
            || animal.Swimming || animal.MountedOn != null || animal.WatchedAttributes.GetInt("generation") > 0
            || animal.WatchedAttributes.GetBool("tamed") || !string.IsNullOrEmpty(animal.WatchedAttributes.GetString("ownerUid"))
            || now - started >= (running ? 8 : 2);

        internal void Detach()
        {
            if (native)
            {
                if (manager.ActiveTasksBySlot[Slot] == this) manager.StopTask(Slot);
                manager.RemoveTask(this);
            }
            else
            {
                manager.OnShouldExecuteTask -= Allow;
                manager.OnTaskStarted -= Yield;
                FinishExecute(true);
            }
        }

        public bool ShouldExecute() => !done && !running && (manager.ActiveTasksBySlot[Slot] is not { } active
            || Ambient(active));
        public void StartExecute()
        {
            running = true;
            var accepted = flee
                ? path.Flee_Async(point, Math.Min(28, radius * 1.5f + 2), .035f, Finish, NoPath, NoPath, 400)
                : path.NavigateTo_Async(point, hunter && !inspect ? .035f : .02f, inspect ? 2.7f : 1.5f, Finish, NoPath, NoPath, 650, 1);
            if (!accepted) { Failed = true; Finish(); }
        }
        // WaypointsTraverser briefly enables forward controls even on no-path.
        private void NoPath() { if (done) return; Failed = true; path.Stop(); Finish(); }
        private void Finish() { running = false; done = true; }
        public void FinishExecute(bool cancelled)
        {
            if (running) path.Stop();
            Finish();
        }
        public bool ContinueExecute(float dt) => !done;
        public bool CanContinueExecute() => true;
        public void OnEntityHurt(DamageSource source, float damage) => FinishExecute(true);
        public void OnEntityDespawn(EntityDespawnData reason) => FinishExecute(true);
        public void OnStateChanged(EnumEntityState beforeState) { }
        public void OnEntityLoaded() { }
        public void OnEntitySpawn() { }
        public void AfterInitialize() { }
        public bool Notify(string key, object data) => false;
    }
}
