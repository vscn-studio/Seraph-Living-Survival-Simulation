using Seraph.World;
using Vintagestory.API.Config;
using Vintagestory.API.Util;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    private TextCommandResult ToggleClosedEyeRest(Session session)
    {
        var entity = session.Player.Entity;
        if (session.ClosedEyeRest != ClosedEyeRestMode.None)
        {
            ClearClosedEyeRest(session);
            return TextCommandResult.Success(L(session.Player, "closed-eye-rest-ended"));
        }
        if (!ReadyForAction(session.Player, out _)
            || !entity.Alive || entity.MountedOn is not null || entity.Swimming
            || entity.ServerControls.TriesToMove || !entity.OnGround
            || entity.ServerControls.IsFlying || entity.ServerControls.IsClimbing
            || entity.ServerControls.DetachedMode || entity.ServerControls.NoClip)
            return TextCommandResult.Error(L(session.Player, "closed-eye-rest-unavailable"));

        if (entity.GetBehavior<EntityBehaviorTiredness>()?.IsSleeping == true)
            return TextCommandResult.Error(L(session.Player, "closed-eye-rest-unavailable"));

        CancelCompetingActions(session);
        session.ClosedEyeRest = entity.ServerControls.FloorSitting
            ? ClosedEyeRestMode.Seated : ClosedEyeRestMode.Reclined;
        // Animation metadata sent only by server is unknown to clients. Sync the
        // state, then let every client's player behavior apply a local native pose.
        entity.WatchedAttributes.SetInt(ClosedEyePose.StateAttribute, (int)session.ClosedEyeRest);
        entity.WatchedAttributes.MarkPathDirty(ClosedEyePose.StateAttribute);
        session.ClosedEyePoseEntity = entity;
        if (session.ClosedEyeRest == ClosedEyeRestMode.Seated)
            return TextCommandResult.Success(L(session.Player, "closed-eye-rest-started"));
        var comfort = session.GroundComfort * SleepEnvironment(session);
        return TextCommandResult.Success(L(session.Player, "ground-rest-started", 100 * comfort));
    }

    private void ValidateClosedEyeRest(Session session)
    {
        if (session.ClosedEyeRest == ClosedEyeRestMode.None) return;
        var entity = session.Player.Entity;
        var tired = entity.GetBehavior<EntityBehaviorTiredness>();
        if (entity.ServerControls.LeftMouseDown || entity.ServerControls.RightMouseDown
            || !entity.Alive || entity.MountedOn is not null || entity.Swimming || entity.ServerControls.TriesToMove
            || !entity.OnGround || entity.ServerControls.IsFlying || entity.ServerControls.IsClimbing
            || entity.ServerControls.DetachedMode || entity.ServerControls.NoClip || entity.ServerControls.Jump
            || session.Teleported || session.GroundSleeping != (tired?.IsSleeping == true))
            ClearClosedEyeRest(session);
    }

    private static void ClearClosedEyeRest(Session session)
    {
        var entity = session.ClosedEyePoseEntity ?? session.Player.Entity;
        session.RestSeconds = 0;
        session.GroundSleeping = false;
        if (entity?.WatchedAttributes.GetBool(ClosedEyePose.SleepAttribute) == true)
        {
            entity.WatchedAttributes.SetBool(ClosedEyePose.SleepAttribute, false);
            entity.WatchedAttributes.MarkPathDirty(ClosedEyePose.SleepAttribute);
            if (entity is EntityAgent { MountedOn: null } && entity.GetBehavior<EntityBehaviorTiredness>() is { IsSleeping: true } tired)
                tired.IsSleeping = false;
        }
        entity?.WatchedAttributes.SetInt(ClosedEyePose.StateAttribute, 0);
        entity?.WatchedAttributes.MarkPathDirty(ClosedEyePose.StateAttribute);
        session.ClosedEyePoseEntity = null;
        session.ClosedEyeRest = ClosedEyeRestMode.None;
    }

    private static void SetMinimum(EntityPlayer entity, int minimum)
    {
        if (entity.WatchedAttributes.GetInt(BedRestProperties.RequiredSurface) == minimum) return;
        entity.WatchedAttributes.SetInt(BedRestProperties.RequiredSurface, minimum);
        entity.WatchedAttributes.MarkPathDirty(BedRestProperties.RequiredSurface);
    }

    private static void ReleaseSleep(Session s)
    {
        ClearClosedEyeRest(s);
        if (s.Player.Entity is { } entity) SetMinimum(entity, 0);
    }

    internal void WakeGroundSleepers()
    {
        foreach (var s in sessions.Values)
            if (s.GroundSleeping) ClearClosedEyeRest(s);
    }

    private static double SleepingSurface(Session s) => s.GroundSleeping ? s.GroundComfort
        : BedRestProperties.Quality((s.Player.Entity.MountedOn as BlockEntityBed)?.Block);

    private static double SleepEnvironment(Session s) => s.Environment is { } e && !s.Sanitation.Raining
        && !s.Player.Entity.Swimming && !s.Player.Entity.FeetInLiquid
        ? BedRestProperties.Environment(e, s.SleepLight) : 0;

    private void ProjectSleep(Session s)
    {
        var entity = s.Player.Entity;
        if (!OwnsPhysiology(entity) || !entity.Alive || s.Deceased
            || entity.GetBehavior<EntityBehaviorTiredness>() is not { } tired)
        {
            if (s.ClosedEyeRest != ClosedEyeRestMode.None) ClearClosedEyeRest(s);
            SetMinimum(entity, 0);
            return;
        }
        var environment = ServerSeconds - s.LastGoodSampleSeconds <= 5 ? SleepEnvironment(s) : 0;
        var need = Math.Max(s.Framework.SleepDebt, Math.Max(s.State.SleepPressure, s.Framework.Fatigue));
        var minimum = BedRestProperties.Minimum(need, environment);
        SetMinimum(entity, minimum);
        if (tired.IsSleeping)
        {
            if (!s.GroundSleeping && entity.MountedOn is not BlockEntityBed) return;
            var surface = SleepingSurface(s);
            // Lower wake threshold prevents rapid cycling as sleep pressure falls.
            if (surface * environment < BedRestProperties.WakeThreshold
                || need <= .05
                || s.GroundSleeping && (StormBlocksSleep() || s.State.ElapsedBioSeconds - s.GroundSleepStart >= 28800))
            {
                if (s.GroundSleeping) ClearClosedEyeRest(s);
                else entity.TryUnmount();
                return;
            }
            s.SleepTimeline.Observe(api.World.Calendar.TotalHours, true, surface);
            NotifySleepDanger(s, s.State, s.Framework);
            return;
        }
        s.SleepDangerMask = 0;
        if (s.ClosedEyeRest != ClosedEyeRestMode.Reclined) return;
        if (100 * s.GroundComfort < minimum || StormBlocksSleep())
        {
            s.RestSeconds = 0;
            return;
        }
        s.RestSeconds += Math.Clamp(s.LastDt, 0, .5);
        if (s.RestSeconds < 3) return;
        s.GroundSleepStart = s.State.ElapsedBioSeconds;
        s.GroundSleeping = true;
        entity.WatchedAttributes.SetBool(ClosedEyePose.SleepAttribute, true);
        entity.WatchedAttributes.MarkPathDirty(ClosedEyePose.SleepAttribute);
        // The native sleep vote, calendar acceleration and the Seraph timeline all use this transition.
        tired.IsSleeping = true;
        s.Player.SendMessage(GlobalConstants.GeneralChatGroup, L(s.Player, "ground-sleep-started"), EnumChatType.Notification);
    }

    private bool StormBlocksSleep() => api.World.Config.GetString("temporalStormSleeping", "0").ToInt() == 0
        && api.ModLoader.GetModSystem<SystemTemporalStability>().StormStrength > 0;
}
