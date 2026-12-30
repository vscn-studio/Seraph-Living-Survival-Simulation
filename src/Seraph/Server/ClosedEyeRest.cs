using Seraph.Core.Framework;
using Seraph.Core.Simulation;
using Seraph.Core.State;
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
        var conditions = SleepAt(session, session.Framework, session.State);
        var status = Admission(session, conditions, ground: true);
        if (status != SleepAdmission.Ready)
            return TextCommandResult.Success(L(session.Player, "sleep-rest-only", L(session.Player, BedRestProperties.Reason(status))));
        return TextCommandResult.Success(L(session.Player, "ground-rest-started", 100 * conditions.Quality(session.GroundComfort)));
    }

    private void ValidateClosedEyeRest(Session session)
    {
        if (session.ClosedEyeRest == ClosedEyeRestMode.None) return;
        var entity = session.Player.Entity;
        var tired = entity.GetBehavior<EntityBehaviorTiredness>();
        var floating = session.GroundSleeping
            && (entity.Swimming || entity.FeetInLiquid || session.Environment?.WaterImmersionFraction > 0);
        if (entity.ServerControls.LeftMouseDown || entity.ServerControls.RightMouseDown
            || !entity.Alive || entity.MountedOn is not null || !floating && entity.Swimming || entity.ServerControls.TriesToMove
            || !floating && !entity.OnGround || entity.ServerControls.IsFlying || entity.ServerControls.IsClimbing
            || entity.ServerControls.DetachedMode || entity.ServerControls.NoClip || entity.ServerControls.Jump
            || session.Teleported || session.GroundSleeping != (tired?.IsSleeping == true))
        {
            if (session.GroundSleeping && entity.Alive)
                WakeNotice(session, entity.Swimming || entity.FeetInLiquid ? "sleep-water" : "sleep-interrupted");
            ClearClosedEyeRest(session);
        }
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

    private static void SetAdmission(EntityPlayer entity, SleepAdmission status)
    {
        if (entity.WatchedAttributes.GetInt(BedRestProperties.AdmissionAttribute) == (int)status) return;
        entity.WatchedAttributes.SetInt(BedRestProperties.AdmissionAttribute, (int)status);
        entity.WatchedAttributes.MarkPathDirty(BedRestProperties.AdmissionAttribute);
    }

    private static void ReleaseSleep(Session s)
    {
        ClearClosedEyeRest(s);
        if (s.Player.Entity is { } entity) SetAdmission(entity, SleepAdmission.Vanilla);
    }

    internal void WakeGroundSleepers()
    {
        foreach (var s in sessions.Values)
            if (s.GroundSleeping)
            {
                WakeNotice(s, StormBlocksSleep() ? "sleep-storm" : "sleep-interrupted");
                ClearClosedEyeRest(s);
            }
    }

    private static SleepSurface SleepingSurface(Session s)
    {
        if (s.GroundSleeping) return new(s.GroundComfort > 0 ? s.GroundComfort : s.GroundSleepSurface);
        var seat = s.Player.Entity.MountedOn as BlockEntityBed;
        return BedRestProperties.Surface(seat?.Block, seat);
    }

    private SleepConditions SleepAt(Session s, FrameworkState frame, BodyState body, bool sleeping = false) =>
        BedRestProperties.Evaluate(s.Environment, s.SleepLight,
            s.Player.Entity.Swimming || s.Player.Entity.FeetInLiquid, s.Sanitation.Raining,
            Treatments.Pain(frame, BloodCirculation.LactateCapacityG(body, s.Profile)),
            Treatments.ComplaintSeverity(frame, "dermatitis"), Treatments.SleepQuality(frame, 0),
            sleeping, frame.BathCoolingC, body.SkinFilmWaterKg);

    private SleepAdmission Admission(Session s, SleepConditions conditions, bool ground)
    {
        if (conditions.Status != SleepAdmission.Ready) return conditions.Status;
        if (ServerSeconds - s.LastGoodSampleSeconds > 5) return SleepAdmission.Waiting;
        if (ground && s.GroundComfort <= 0) return SleepAdmission.NoGround;
        if (StormBlocksSleep()) return SleepAdmission.Storm;
        return SleepAdmission.Ready;
    }

    private static void WakeNotice(Session s, string key) =>
        s.Player.SendMessage(GlobalConstants.GeneralChatGroup, L(s.Player, "sleep-woke", L(s.Player, key)), EnumChatType.Notification);

    private void ReportSleep(Session s, SleepConditions conditions, double surface)
    {
        var quality = conditions.Quality(surface);
        var percent = (int)Math.Round(100 * quality);
        if (s.ReportedSleepQuality >= 0 && (Math.Abs(s.ReportedSleepQuality - percent) < 10
            || ServerSeconds - s.LastSleepNotice < 5)) return;
        s.ReportedSleepQuality = percent;
        s.LastSleepNotice = ServerSeconds;
        var detail = BedRestProperties.Details(surface, conditions.Factors, quality,
            settings.Config.EnableClinicalEffects, s.Player.LanguageCode);
        s.Player.SendMessage(GlobalConstants.GeneralChatGroup,
            L(s.Player, quality < .5 ? "sleep-poor" : "sleep-quality", percent, detail), EnumChatType.Notification);
    }

    // Native bed interactions can happen before the next 250 ms session tick.
    // Refresh the replicated gate from the live server session at the point of use.
    internal void RefreshBedSleepAdmission(IServerPlayer player)
    {
        if (Current(player, out var session)) ProjectSleep(session);
    }

    private void ProjectSleep(Session s)
    {
        var entity = s.Player.Entity;
        if (!OwnsPhysiology(entity) || !entity.Alive || s.Deceased
            || entity.GetBehavior<EntityBehaviorTiredness>() is not { } tired)
        {
            if (s.ClosedEyeRest != ClosedEyeRestMode.None) ClearClosedEyeRest(s);
            SetAdmission(entity, SleepAdmission.Vanilla);
            return;
        }
        var conditions = SleepAt(s, s.Framework, s.State, tired.IsSleeping);
        var status = Admission(s, conditions, ground: false);
        SetAdmission(entity, status);
        if (tired.IsSleeping)
        {
            if (!s.GroundSleeping && entity.MountedOn is not BlockEntityBed) return;
            var surface = SleepingSurface(s);
            var wet = conditions.Factors & (SleepFactors.Immersed | SleepFactors.Rain);
            if (wet != s.WetWarning && wet != SleepFactors.None)
                s.Player.SendMessage(GlobalConstants.GeneralChatGroup,
                    L(s.Player, wet == SleepFactors.Immersed ? "sleep-wet-water" : "sleep-wet-rain"), EnumChatType.Notification);
            s.WetWarning = wet;
            var reason = status == SleepAdmission.Storm ? "sleep-storm"
                : s.GroundSleeping && s.GroundComfort <= 0 && wet != SleepFactors.Immersed ? "sleep-no-ground" : null;
            if (reason != null)
            {
                if (s.GroundSleeping)
                {
                    WakeNotice(s, reason);
                    ClearClosedEyeRest(s);
                }
                else entity.TryUnmount(); // ObserveNativeSleep reports the storm on dismount.
                return;
            }
            if (status == SleepAdmission.Ready) ReportSleep(s, conditions.WithBedding(surface), surface.Quality);
            s.SleepTimeline.Observe(api.World.Calendar.TotalHours, true, surface);
            NotifySleepDanger(s, s.State, s.Framework);
            return;
        }
        s.SleepDangerMask = 0;
        if (s.ClosedEyeRest != ClosedEyeRestMode.Reclined) return;
        if (status != SleepAdmission.Ready || s.GroundComfort <= 0)
        {
            s.RestSeconds = 0;
            return;
        }
        s.RestSeconds += Math.Clamp(s.LastDt, 0, .5);
        if (s.RestSeconds < 3) return;
        s.GroundSleepSurface = s.GroundComfort;
        s.GroundSleeping = true;
        entity.WatchedAttributes.SetBool(ClosedEyePose.SleepAttribute, true);
        entity.WatchedAttributes.MarkPathDirty(ClosedEyePose.SleepAttribute);
        // The native sleep vote, calendar acceleration and the Seraph timeline all use this transition.
        tired.IsSleeping = true;
        ReportSleep(s, conditions, s.GroundComfort);
    }

    private bool StormBlocksSleep() => api.World.Config.GetString("temporalStormSleeping", "0").ToInt() == 0
        && api.ModLoader.GetModSystem<SystemTemporalStability>().StormStrength > 0;
}
