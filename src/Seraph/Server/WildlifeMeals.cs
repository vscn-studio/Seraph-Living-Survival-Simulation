using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private const string MealFill = "vsslssmodMealFill";
    private const string NativeMeal = "lastMealEatenTotalHours";
    private const double Full = .25;

    private static bool WildAnimal(EntityAgent a) => a.Alive && a.MountedOn == null
        && a.WatchedAttributes.GetInt("generation") == 0 && !a.WatchedAttributes.GetBool("tamed")
        && string.IsNullOrEmpty(a.WatchedAttributes.GetString("ownerUid"));

    internal static double Appetite(EntityAgent animal, double hours)
    {
        // Stock hunger.saturation counts breeding/growth portions and can remain
        // unchanged for days. Only a real current/max pair measures a live reserve.
        var attrs = animal.WatchedAttributes;
        if (animal.GetBehavior<EntityBehaviorEmotionStates>()?.IsInEmotionState("saturated") == true) return 0;
        var hunger = attrs.GetTreeAttribute("hunger");
        var maximum = hunger?.GetDecimal("maxsaturation") ?? 0;
        if (maximum > 0 && hunger!.HasAttribute("currentsaturation"))
        {
            var ratio = hunger.GetDecimal("currentsaturation") / maximum;
            if (double.IsFinite(ratio)) return 1 - Math.Clamp(ratio, 0, 1);
        }
        var bite = attrs.GetDouble(FedAt, double.NegativeInfinity);
        var meal = attrs.GetDouble(NativeMeal, double.NegativeInfinity);
        if (bite > hours) bite = double.NegativeInfinity;
        if (meal > hours) meal = double.NegativeInfinity;
        var elapsed = hours - Math.Max(bite, meal);
        if (!double.IsFinite(elapsed) || elapsed >= 6) return 1;
        var fill = meal > bite ? 1 : attrs.GetDouble(MealFill, 1);
        return double.IsFinite(fill) ? 1 - Math.Clamp(fill - elapsed / 6, 0, 1) : 1;
    }

    internal static double PortionFill(double kg, double servings)
    {
        if (!double.IsFinite(kg) || kg <= 0) kg = 75;
        if (!double.IsFinite(servings) || servings <= 0) servings = 1;
        return Math.Clamp(servings / Math.Clamp(Math.Pow(kg / 15, .7), 1, 9), .05, 1);
    }

    private static void EatPortion(EntityAgent animal, double hours, double gain)
    {
        var attrs = animal.WatchedAttributes;
        var fill = Math.Min(1, 1 - Appetite(animal, hours) + gain);
        attrs.SetDouble(FedAt, hours);
        attrs.SetDouble(MealFill, fill);
        attrs.SetDouble(NativeMeal, hours);
        var hunger = attrs.GetTreeAttribute("hunger");
        if (hunger?.GetDecimal("maxsaturation") is > 0 && hunger.HasAttribute("currentsaturation"))
        {
            var max = hunger.GetDecimal("maxsaturation");
            if (double.IsFinite(max))
            {
                if (hunger["currentsaturation"] is DoubleAttribute) hunger.SetDouble("currentsaturation", max * fill);
                else if (hunger["currentsaturation"] is FloatAttribute) hunger.SetFloat("currentsaturation", (float)(max * fill));
                attrs.MarkPathDirty("hunger");
            }
        }
        else if (animal.Code.Domain == "game" && animal.GetBehavior<EntityBehaviorMultiplyBase>() != null)
        {
            // Credit one physical portion once, as in AiTaskSeekFoodAndEat.
            if (hunger == null) attrs["hunger"] = hunger = new TreeAttribute();
            hunger.SetFloat("saturation", hunger.GetFloat("saturation") + 1);
            attrs.MarkPathDirty("hunger");
        }
    }

    private readonly Dictionary<long, MealGuard> mealGuards = [];

    // Recheck both slots, including forced or already running tasks. Never
    // take ownership of another mod's derived task.
    private sealed class MealGuard(ScentCoordinator owner, EntityAgent animal, AiTaskManager manager)
    {
        internal AiTaskManager Manager => manager;
        internal bool Forced(IAiTask task, IAiTask? previous) => Allow(task);
        internal bool Allow(IAiTask task)
        {
            if (!WildAnimal(animal)) return true;
            var now = animal.World.ElapsedMilliseconds / 1000d;
            if (owner.Countering(animal.EntityId, now) && !owner.Alarmed(animal.EntityId, now)
                && (task.GetType() == typeof(AiTaskFleeEntity) || task.GetType() == typeof(AiTaskStayCloseToEntity)
                    || task.GetType() == typeof(AiTaskSeekFoodAndEat) || Movement.Ambient(task))) return false;
            if (task.GetType() == typeof(AiTaskFleeEntity) && ((AiTaskFleeEntity)task).TargetEntity is EntityPlayer from)
                return !owner.PursuingPlayer(animal, from, now);
            if (owner.recovering.Contains(animal.EntityId)
                && (task.GetType() == typeof(AiTaskWander) || task.GetType() == typeof(AiTaskStayCloseToEntity))) return false;
            if (task.GetType() == typeof(AiTaskSeekEntity) || task.GetType() == typeof(AiTaskMeleeAttack))
            {
                return ((AiTaskBaseTargetable)task).TargetEntity is { } victim
                    ? owner.PermitAttack(animal, victim, now, false)
                    : task is AiTaskSeekEntity && owner.AvailableHunter(animal, now);
            }
            if (task.GetType() == typeof(AiTaskStayCloseToEntity) && owner.orders.TryGetValue(animal.EntityId, out var route)
                && route.Action == "DenFeed") return false;
            if ((task.GetType() == typeof(AiTaskWander) || task.GetType() == typeof(AiTaskStayCloseToEntity)
                || task.GetType() == typeof(AiTaskSeekFoodAndEat))
                && owner.Alarmed(animal.EntityId, animal.World.ElapsedMilliseconds / 1000d)) return false;
            if (Movement.Ambient(task))
                return !owner.minds.TryGetValue(animal.EntityId, out var m) || !m.Eating && m.InspectUntil <= animal.World.ElapsedMilliseconds / 1000d;
            return task.GetType() != typeof(AiTaskSeekFoodAndEat)
                || !owner.carried.ContainsKey(animal.EntityId) && Appetite(animal, animal.World.Calendar.TotalHours) > Full;
        }

        internal void Recheck()
        {
            for (var slot = 0; slot < manager.ActiveTasksBySlot.Length; slot++)
                if (manager.ActiveTasksBySlot[slot] is AiTaskFleeEntity or AiTaskSeekEntity or AiTaskMeleeAttack or AiTaskStayCloseToEntity or AiTaskSeekFoodAndEat or AiTaskWander
                    && !Allow(manager.ActiveTasksBySlot[slot]!)) manager.StopTask(slot);
        }
    }

    private void WatchMeals(EntityAgent animal)
    {
        if (animal.Code is not { Domain: "game" } code
            || !(code.Path.StartsWith("wolf-", StringComparison.Ordinal) || code.Path.StartsWith("bear-", StringComparison.Ordinal) || code.Path.StartsWith("hyena-", StringComparison.Ordinal)
                || code.Path.StartsWith("fox-", StringComparison.Ordinal) || code.Path.StartsWith("raccoon-", StringComparison.Ordinal))
            || code.Path.StartsWith("bear-panda-", StringComparison.Ordinal)) return;
        var manager = animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (mealGuards.TryGetValue(animal.EntityId, out var old) && old.Manager == manager) return;
        ReleaseMeals(animal.EntityId);
        if (manager == null) return;
        var guard = new MealGuard(this, animal, manager);
        manager.OnShouldExecuteTask += guard.Allow;
        manager.OnExecuteTask += guard.Forced;
        mealGuards[animal.EntityId] = guard;
    }

    private void ReleaseMeals(long id)
    {
        if (!mealGuards.Remove(id, out var guard)) return;
        guard.Manager.OnShouldExecuteTask -= guard.Allow;
        guard.Manager.OnExecuteTask -= guard.Forced;
    }

    private void KilledPrey(Entity victim, DamageSource damage)
    {
        // The native melee task already accounts for its kill and harvest yield.
        // Show that meal only for the killer, never consume the loot a second time.
        if (!Biological(victim) || damage?.GetCauseEntity() is not EntityAgent killer
            || !mealGuards.ContainsKey(killer.EntityId) || !WildAnimal(killer)
            || killer.Pos.Dimension != victim.Pos.Dimension || killer.Pos.SquareDistanceTo(victim.Pos) > 9) return;
        if (!minds.TryGetValue(killer.EntityId, out var m)) minds[killer.EntityId] = m = new Mind(killer.EntityId);
        m.KillId = victim.EntityId;
        m.KillUntil = api.World.ElapsedMilliseconds / 1000d + 6;
    }

    private static void Face(EntityAgent animal, Source target)
    {
        var dx = target.X - animal.Pos.X;
        var dz = target.Z - animal.Pos.Z;
        if (dx*dx + dz*dz > .01) animal.Pos.Yaw = (float)Math.Atan2(dx, dz);
    }

    private static void PoseMeal(EntityAgent animal, Mind m, Source source, double seconds)
    {
        if (animal.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is { } manager
            && manager.ActiveTasksBySlot[0] is { } active && Movement.Ambient(active)) manager.StopTask(0);
        Face(animal, source);
        m.NextBite = seconds + 8;
        m.EatUntil = seconds + 2.5;
        m.Eating = true;
        m.State = "Feeding";
        m.Last = null;
        m.Target = source;
        var path = animal.Code.Path;
        // Adult foxes and hyenas have no eat clip in 1.22.8. Use their
        // ground sniff and a small chewing motion instead of a missing clip.
        var stock = animal.Code.Domain == "game";
        var hasEat = stock && (path.StartsWith("wolf-", StringComparison.Ordinal) || path.StartsWith("bear-", StringComparison.Ordinal) || path.StartsWith("raccoon-", StringComparison.Ordinal)
            || path.StartsWith("pig-", StringComparison.Ordinal) || path.StartsWith("fox-", StringComparison.Ordinal) && path.Contains("-baby-"));
        var sniff = stock && (path.StartsWith("fox-", StringComparison.Ordinal) || path.StartsWith("hyena-", StringComparison.Ordinal)) && !path.Contains("-baby-");
        if (animal.AnimManager is { } anim && (hasEat || sniff))
        {
            var clip = hasEat ? "eat" : "sniff";
            if (!anim.IsAnimationActive(clip))
            {
                var meta = new AnimationMetaData { Code = clip, Animation = clip, AnimationSpeed = 1 }.Init();
                if (anim.StartAnimation(meta)) m.Animation = meta;
            }
        }
        if (m.Animation == null || !hasEat)
        {
            m.Previous = animal.Pos.HeadPitch;
            animal.Pos.HeadPitch = -.55f;
            m.Pose = -.55f;
            animal.WatchedAttributes.SetInt("vsslssmodSniff", 2);
        }
        if (stock)
        {
            var small = path.Contains("-baby-") || path.StartsWith("fox-", StringComparison.Ordinal) || path.StartsWith("raccoon-", StringComparison.Ordinal);
            var sound = small ? "animal-eat-small" : path.StartsWith("pig-", StringComparison.Ordinal) ? "animal-eat2" : "animal-eat1";
            animal.World.PlaySoundAt(new AssetLocation("game:sounds/creature/" + sound), animal, null, true, 14, .65f);
        }
    }
}
