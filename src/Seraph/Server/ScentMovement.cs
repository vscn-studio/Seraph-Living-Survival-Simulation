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
        if (!flee && animal.WatchedAttributes.GetDouble("vsslssmodFatigue", 0) >= .92) return false;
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
        private Vec3d lastPosition = animal.Pos.XYZ.Clone();
        private double lastProgress;
        private double animationSampleAt;
        private Vec3d animationSamplePosition = animal.Pos.XYZ.Clone();
        internal bool Failed { get; private set; }
        internal bool Native => native;
        private AnimationMetaData? travelAnimation;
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
            if (Ambient(task)) return false;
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
            if (running && now - lastProgress >= 7) return Failed = true;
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
        public void StartExecute()
        {
            var dx = point.X - animal.Pos.X;
            var dz = point.Z - animal.Pos.Z;
            var sprinting = flee || hunter && !inspect && dx * dx + dz * dz > 64;
            var mobility = Math.Clamp(animal.WatchedAttributes.GetFloat("vsslssmodWildlifeSpeedFactor", 1), .25f, 1f);
            var baseSpeed = sprinting ? .035f : .02f;
            running = true;
            var accepted = flee
                ? path.Flee_Async(point, Math.Min(28, radius * 1.5f + 2), baseSpeed * mobility, Finish, NoPath, NoPath, 400)
                : path.NavigateTo_Async(point, baseSpeed * mobility, inspect ? 2.7f : 1.5f, Finish, NoPath, NoPath, 650, 1);
            if (!accepted) { Failed = true; Finish(); return; }
            animationSampleAt = started;
            animationSamplePosition.Set(animal.Pos.X, animal.Pos.InternalY, animal.Pos.Z);
            if (done || animal.AnimManager is not { } animations) return;
            var stock = SelectTravelAnimation(animal.Properties?.Client?.Animations, sprinting);
            if (stock == null) return;
            travelAnimation = stock.Clone();
            travelAnimation.AnimationSpeed = 1f;
            if (!animations.StartAnimation(travelAnimation)) travelAnimation = null;
        }

        private void SyncTravelAnimation(double now)
        {
            if (travelAnimation is not { } clip || animal.AnimManager is not { } animations) return;
            var elapsed = now - animationSampleAt;
            if (elapsed < .35) return;
            var dx = animal.Pos.X - animationSamplePosition.X;
            var dz = animal.Pos.Z - animationSamplePosition.Z;
            var actual = Math.Sqrt(dx * dx + dz * dz) / elapsed;
            var expected = flee || hunter && !inspect ? .035 : .02;
            clip.AnimationSpeed = (float)Math.Clamp(actual / Math.Max(.005, expected), .55, 1.45);
            animationSamplePosition.Set(animal.Pos.X, animal.Pos.InternalY, animal.Pos.Z);
            animationSampleAt = now;
            if (actual < .002 && now - lastProgress >= 1.1)
            {
                if (animations.ActiveAnimationsByAnimCode?.GetValueOrDefault(clip.Animation) == clip)
                    animations.StopAnimation(clip.Animation);
                travelAnimation = null;
            }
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
