using Seraph.Network;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    internal void ApplyTea(EntityPlayer entity, float litres, string quality)
    {
        if (!OwnsPhysiology(entity) || !entity.Alive || !settings.Config.EnableClinicalEffects
            || paused || !ClosedEyeAwake(entity)) return;
        var s = SessionFor(entity);
        var now = s.State.ElapsedBioSeconds;
        var next = RestFeedback.DrinkTea(s.Framework, now, Math.Round(litres, 6), quality, settings.Config.SleepPressureRiseSeconds);
        if (s.Deceased || ReferenceEquals(next, s.Framework)) return;
        s.Framework = next;
        s.Player.SendMessage(GlobalConstants.GeneralChatGroup,
            L(s.Player, "tea-alertness", Math.Ceiling((next.TeaUntilBioSeconds - now) / 60)), EnumChatType.Notification);
    }

    private static string TeaDetail(Session s)
    {
        var now = s.State.ElapsedBioSeconds;
        var active = s.Framework.TeaUntilBioSeconds > now;
        var until = active ? s.Framework.TeaUntilBioSeconds : s.Framework.NextTeaBioSeconds;
        return until <= now ? "" : "\n" + L(s.Player, active ? "tea-alertness" : "tea-cooldown", Math.Ceiling((until - now) / 60));
    }

    private static double EyePressure(Session s) =>
        Math.Max(0, s.State.SleepPressure - RestFeedback.TeaOffset(s.Framework, s.State.ElapsedBioSeconds));

    private void AdvanceSleepEyes(Session s, bool advancing, double dt)
    {
        var eligible = advancing && OwnsPhysiology(s.Player.Entity) && settings.Config.EnableClinicalEffects
            && settings.Config.EnableSymptomVisuals && ClosedEyeAwake(s.Player.Entity)
            && s.ClosedEyeRest == ClosedEyeRestMode.None
            && s.Framework.AlertnessReliefUntilBioSeconds <= s.State.ElapsedBioSeconds;
        s.SleepEyes.Advance(dt, eligible ? EyePressure(s) : 0);
        s.SleepEyesUpdatedAt = ServerSeconds;
    }

    private bool EyesClosed(Session s) => s.ClosedEyeRest != ClosedEyeRestMode.None
        || !ClosedEyeAwake(s.Player.Entity)
        // Hits may arrive between coordinator ticks: evaluate the current phase without advancing it twice.
        || s.SleepEyes.ClosureAfter(paused || !double.IsFinite(s.SleepEyesUpdatedAt) ? 0
            : ServerSeconds - s.SleepEyesUpdatedAt, EyePressure(s)) >= 1;

    private static SleepEyeSnapshot SleepEyeProjection(Session s)
    {
        var phase = s.SleepEyes.Capture();
        return new() { OpenTime = phase.OpenTime, Phase = phase.Phase, Hold = phase.Hold,
            Closing = phase.Closing, Sequence = phase.Sequence };
    }
}
