using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, Movement> moves = [];
    private readonly List<long> finishedMoves = [];
    private readonly Dictionary<long, (double X, double Z, double Since, IAiTask? Task, AnimationMetaData? Paused)> strides = [];
    private readonly Queue<long> strideChecks = new();

    // A native escape task may keep restarting while the same wall pins the
    // animal. Keep the displacement history across those starts, but never
    // resume an animation that belonged to a different task.
    private void WatchStride(EntityAgent a, double now)
    {
        if (a.Code.Domain == "game" && a.AnimManager != null
            && strides.TryAdd(a.EntityId, (a.Pos.X, a.Pos.Z, now, null, null)))
            strideChecks.Enqueue(a.EntityId);
    }

    private void CheckStrides(double now)
    {
        var budget = Math.Min(24, strideChecks.Count);
        while (budget-- > 0)
        {
            var id = strideChecks.Dequeue();
            if (!strides.TryGetValue(id, out var last)) continue;
            if (tracked.GetValueOrDefault(id) is not EntityAgent { State: EnumEntityState.Active, Swimming: false } a
                || !WildAnimal(a) || a.AnimManager is not { } anim)
            {
                strides.Remove(id);
                continue;
            }
            strideChecks.Enqueue(id);
            var task = a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager?.ActiveTasksBySlot[0];
            var x = a.Pos.X; var z = a.Pos.Z;
            // Only a stationary, unoccupied animal turns to sample a scent.
            // Wander, look-around, pathfinding and attacks own their own yaw.
            if (task == null && Math.Abs(x-last.X) + Math.Abs(z-last.Z) < .015 && !moves.ContainsKey(id)
                && minds.TryGetValue(id, out var mind) && mind.State is "AirSniff" or "GroundSniff"
                && mind.Pose != null && mind.Target is { } scent && scent.Dimension == a.Pos.Dimension)
                a.Pos.Yaw = ScentHeading(a.Pos.Yaw, scent.X - x, scent.Z - z);
            if (task == null || task.GetType() != typeof(AiTaskFleeEntity) && task.GetType() != typeof(AiTaskSeekEntity)
                && task.GetType() != typeof(AiTaskStayCloseToEntity) && task.GetType() != typeof(AiTaskWander))
            {
                strides[id] = (x, z, now, null, null);
                continue;
            }
            if (Math.Abs(x - last.X) + Math.Abs(z - last.Z) > .04)
            {
                if (task == last.Task && last.Paused != null && !anim.IsAnimationActive(last.Paused.Animation))
                    anim.StartAnimation(last.Paused);
                strides[id] = (x, z, now, task, null);
                continue;
            }
            if (now - last.Since < .35 || anim.ActiveAnimationsByAnimCode == null) continue;
            foreach (var (name, clip) in anim.ActiveAnimationsByAnimCode)
            {
                if (name is not ("run" or "walk" or "canter" or "trot")) continue;
                strides[id] = (x, z, last.Since, task, clip);
                anim.StopAnimation(name);
                break;
            }
        }
    }

    internal static float ScentHeading(float yaw, double dx, double dz)
    {
        if (dx*dx + dz*dz < .75*.75) return yaw;
        var delta = Math.IEEERemainder(Math.Atan2(dx, dz) - yaw, Math.Tau);
        if (Math.Abs(delta) < .15) return yaw;
        return (float)(yaw + Math.Clamp(delta, -.18, .18));
    }

    internal static bool VerifiedWolf(AssetLocation code, AiTaskManager manager)
        => code.Domain == "game" && code.Path is "wolf-eurasian-adult-male" or "wolf-eurasian-adult-female"
            && manager.AllTasks.Any(t => t.GetType() == typeof(AiTaskSeekEntity) && t.Slot == 0)
            && manager.AllTasks.Any(t => t.GetType() == typeof(AiTaskWander) && t.Slot == 0);

    private bool StartMove(EntityAgent animal, Source target, ScentResponse response, double seconds, bool approach = false, bool escape = false)
    {
        var flee = target.Kind == SourceKind.Fire || response == ScentResponse.Avoid;
        var counter = approach && response == ScentResponse.Aggressive
            && target.Kind is SourceKind.Carrier or SourceKind.LivePredator;
        var hunt = approach && target.Kind == SourceKind.LivePrey;
        if (!flee && !escape && !counter && !hunt && orders.GetValueOrDefault(animal.EntityId).Action != "Withdraw"
            && (recovering.Contains(animal.EntityId) || animal.WatchedAttributes.GetDouble("vsslssmodFatigue", 0) >= .88)) return false;
        if (!flee && !approach && target.DistanceSquared(animal.Pos) <= 4) return false;
        if (moves.ContainsKey(animal.EntityId) || animal.GetBehavior<EntityBehaviorTaskAI>() is not { PathTraverser: not null } ai)
            return false;
        var manager = ai.TaskManager;
        var active = manager.ActiveTasksBySlot[0];
        if (active != null && !Movement.Ambient(active)) return false;
        if (active is null && ai.PathTraverser.Active) return false;
        var position = new Vec3d(target.X, target.Y + animal.Pos.InternalY - animal.Pos.Y, target.Z);
        var radius = target.Range;
        if (flee && !escape && minds.TryGetValue(animal.EntityId, out var mind))
            radius = DetectionRadius(target, animal.Pos, response, mind.Wx, mind.Wz, mind.Appetite, mind.Courage);
        var move = new Movement(animal, manager, ai.PathTraverser, position, flee,
            response == ScentResponse.Aggressive, seconds, VerifiedWolf(animal.Code, manager), (float)radius, target.Kind == SourceKind.Downed, approach, hauls.GetValueOrDefault(animal.EntityId)?.Drag == true, escape,
            counter || target.Kind == SourceKind.LivePrey && !flee);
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
        finishedMoves.Clear();
        foreach (var (id, move) in moves)
        {
            if (!move.Expired(seconds) && api.World.LoadedEntities.ContainsKey(id)) continue;
            if (move.Failed) Penalize(id, seconds);
            finishedMoves.Add(id);
        }
        foreach (var id in finishedMoves) CancelMove(id);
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
        Vec3d point, bool flee, bool hunter, double started, bool native, float radius = 12, bool inspect = false, bool approach = false, bool drag = false, bool escape = false, bool pursuit = false) : IAiTask
    {
        private bool done, running;
        private Vec3d lastPosition = animal.Pos.XYZ.Clone();
        private double lastProgress;
        private double animationSampleAt;
        private bool travelPlaying;
        private Vec3d animationSamplePosition = animal.Pos.XYZ.Clone();
        internal bool Failed { get; private set; }
        internal bool Native => native;
        internal bool Pursuit => pursuit;
        private AnimationMetaData? travelAnimation;
        public string Id => "vsslssmod-scent";
        public int Slot => 0;
        public float Priority => flee || escape ? 1.55f : 1.36f;
        public float PriorityForCancel => Priority;
        public string ProfilerName { get; set; } = "vsslssmod-scent";

        internal static bool Ambient(IAiTask task) => task.GetType() == typeof(AiTaskIdle)
            || task.GetType() == typeof(AiTaskWander) || task.GetType() == typeof(AiTaskLookAround)
            || task.GetType() == typeof(AiTaskWanderR) || task.GetType() == typeof(AiTaskIdleR)
            || task.GetType() == typeof(AiTaskLookAroundR);

        internal bool Begin()
        {
            lastProgress = started;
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
            if (Ambient(task) || escape && (task.GetType() == typeof(AiTaskSeekEntity)
                || task.GetType() == typeof(AiTaskMeleeAttack))) return false;
            FinishExecute(true);
            return true;
        }

        private void Yield(IAiTask task)
        {
            // Forced tasks can bypass OnShouldExecuteTask. Their path is already live.
            if (task.Slot == Slot && !ReferenceEquals(task, this)) FinishExecute(true);
        }

        internal bool Expired(double now)
        {
            if (done || !animal.Alive || animal.State != EnumEntityState.Active || animal.Swimming || animal.MountedOn != null
                || animal.WatchedAttributes.GetBool("tamed")
                || !string.IsNullOrEmpty(animal.WatchedAttributes.GetString("ownerUid"))) return true;
            if (animal.Pos.XYZ.SquareDistanceTo(lastPosition) >= .04)
            {
                lastPosition.Set(animal.Pos.X, animal.Pos.InternalY, animal.Pos.Z);
                lastProgress = now;
            }
            if (now - started >= 45) return Failed = true;
            // Keep the traverser safety bound compatible with the native task
            // cadence. Animation is stopped much earlier when there is no
            // displacement, so a stalled path cannot look like walking in
            // place while the server gives it time to recover.
            if (running && now - lastProgress >= 2.5) return Failed = true;
            SyncTravelAnimation(now);
            return !running && now - started >= 2;
        }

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
        // The physics step applies mobility to both native and scent paths.
        // Passing it to the traverser as well would square it and freeze it until repathing.
        private const float ChaseSpeed = .052f;

        // Keep the task and its playing clip alive while the traverser replaces
        // the route. Stopping the task here caused a visible gap on every turn.
        internal bool Redirect(Source goal)
        {
            if (!pursuit || !running || done || goal.Kind is not (SourceKind.LivePrey or SourceKind.Carrier or SourceKind.LivePredator)) return false;
            var next = new Vec3d(goal.X, goal.Y + animal.Pos.InternalY - animal.Pos.Y, goal.Z);
            return path.NavigateTo_Async(next, ChaseSpeed, .75f, Finish, NoPath, NoPath, 650, 1);
        }

        public void StartExecute()
        {
            var dx = point.X - animal.Pos.X;
            var dz = point.Z - animal.Pos.Z;
            var sprinting = pursuit || flee || escape || hunter && !inspect && dx * dx + dz * dz > 64;
            var baseSpeed = pursuit ? ChaseSpeed : sprinting ? .042f : drag ? .012f : .02f;
            running = true;
            var accepted = flee
                ? path.Flee_Async(point, Math.Min(28, radius * 1.5f + 2), baseSpeed, Finish, NoPath, NoPath, 400)
                : path.NavigateTo_Async(point, baseSpeed, inspect ? 2.7f : approach ? .75f : 1.35f, Finish, NoPath, NoPath, 650, 1);
            if (!accepted) { Failed = true; Finish(); return; }
            animationSampleAt = started;
            animationSamplePosition.Set(animal.Pos.X, animal.Pos.InternalY, animal.Pos.Z);
            if (done || animal.AnimManager is not { } animations) return;
            var stock = SelectTravelAnimation(animal.Properties?.Client?.Animations, sprinting);
            if (stock == null) return;
            travelAnimation = stock.Clone();
            travelAnimation.AnimationSpeed = sprinting ? 2f : 1f;
            // Wait for displacement before playing locomotion. Asynchronous
            // path requests often finish without taking even one step.
            travelPlaying = false;
        }

        private void SyncTravelAnimation(double now)
        {
            if (travelAnimation is not { } clip || animal.AnimManager is not { } animations) return;
            var elapsed = now - animationSampleAt;
            if (elapsed < .09) return;
            var dx = animal.Pos.X - animationSamplePosition.X;
            var dz = animal.Pos.Z - animationSamplePosition.Z;
            var actual = Math.Sqrt(dx * dx + dz * dz) / elapsed;
            animationSamplePosition.Set(animal.Pos.X, animal.Pos.InternalY, animal.Pos.Z);
            animationSampleAt = now;
            if (actual < .08)
            {
                if (travelPlaying && now - lastProgress > .35
                    && animations.ActiveAnimationsByAnimCode?.GetValueOrDefault(clip.Animation) == clip)
                { animations.StopAnimation(clip.Animation); travelPlaying = false; }
                return;
            }
            if (!travelPlaying) travelPlaying = animations.StartAnimation(clip);
        }

        internal static AnimationMetaData? SelectTravelAnimation(IEnumerable<AnimationMetaData>? available, bool running)
        {
            if (available == null) return null;
            var animations = available.ToArray();
            AnimationMetaData? Find(string code) => animations.FirstOrDefault(candidate =>
                string.Equals(candidate.Code, code, StringComparison.OrdinalIgnoreCase));
            return running ? Find("run") ?? Find("walk") : Find("walk") ?? Find("run");
        }

        // WaypointsTraverser briefly enables forward controls even on no-path.
        private void NoPath() { if (done) return; Failed = true; path.Stop(); Finish(); }
        private void Finish()
        {
            if (travelAnimation is { } clip && animal.AnimManager is { } animations
                && animations.ActiveAnimationsByAnimCode?.GetValueOrDefault(clip.Animation) == clip)
                animations.StopAnimation(clip.Animation);
            travelAnimation = null;
            running = false;
            done = true;
        }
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
