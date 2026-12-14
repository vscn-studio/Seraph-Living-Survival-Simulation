using Seraph.Core.Framework;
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
        var floating = session.GroundSleeping && AcceleratingSleep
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

    private static double SleepingSurface(Session s) => s.GroundSleeping
        ? s.GroundComfort > 0 ? s.GroundComfort : s.GroundSleepSurface
        : BedRestProperties.Quality((s.Player.Entity.MountedOn as BlockEntityBed)?.Block);

    private static double SleepNeed(Session s) =>
        Math.Max(s.Framework.SleepDebt, Math.Max(s.State.SleepPressure, s.Framework.Fatigue));

    private SleepConditions SleepAt(Session s, FrameworkState frame, BodyState body, bool sleeping = false) =>
        BedRestProperties.Evaluate(s.Environment, s.SleepLight,
            s.Player.Entity.Swimming || s.Player.Entity.FeetInLiquid, s.Sanitation.Raining,
            Treatments.Pain(frame, BloodCirculation.LactateCapacityG(body, s.Profile)),
            Treatments.ComplaintSeverity(frame, "dermatitis"), Treatments.SleepQuality(frame, 0),
            sleeping && AcceleratingSleep, frame.BathCoolingC, body.SkinFilmWaterKg);

    private SleepAdmission Admission(Session s, SleepConditions conditions, bool ground)
    {
        if (conditions.Status != SleepAdmission.Ready) return conditions.Status;
        if (ServerSeconds - s.LastGoodSampleSeconds > 5) return SleepAdmission.Waiting;
        if (ground && s.GroundComfort <= 0) return SleepAdmission.NoGround;
        if (StormBlocksSleep()) return SleepAdmission.Storm;
        return SleepNeed(s) < BedRestProperties.MinimumNeed ? SleepAdmission.Alert : SleepAdmission.Ready;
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
            var wet = conditions.Factors.HasFlag(SleepFactors.Immersed) ? SleepAdmission.Water
                : conditions.Factors.HasFlag(SleepFactors.Rain) ? SleepAdmission.Rain : SleepAdmission.Vanilla;
            if (wet != s.WetWarning && wet != SleepAdmission.Vanilla)
                s.Player.SendMessage(GlobalConstants.GeneralChatGroup,
                    L(s.Player, wet == SleepAdmission.Water ? "sleep-wet-water" : "sleep-wet-rain"), EnumChatType.Notification);
            s.WetWarning = wet;
            var reason = status is not (SleepAdmission.Ready or SleepAdmission.Alert) ? BedRestProperties.Reason(status)
                : s.GroundSleeping && s.GroundComfort <= 0 && wet != SleepAdmission.Water ? "sleep-no-ground"
                : s.MorningHour is { } dawn ? api.World.Calendar.TotalHours >= dawn ? "sleep-dawn" : null
                : SleepNeed(s) <= .05 ? "sleep-rested"
                : s.GroundSleeping && s.State.ElapsedBioSeconds - s.GroundSleepStart >= 28800 ? "sleep-limit" : null;
            if (reason != null)
            {
                WakeNotice(s, reason);
                if (s.GroundSleeping) ClearClosedEyeRest(s);
                else entity.TryUnmount();
                return;
            }
            ReportSleep(s, conditions, surface);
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
        s.GroundSleepStart = s.State.ElapsedBioSeconds;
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
