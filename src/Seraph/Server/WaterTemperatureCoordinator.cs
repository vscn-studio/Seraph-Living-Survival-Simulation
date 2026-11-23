using System.Globalization;
using Seraph.Core.Framework;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    private double ColdWaterResistance()
    {
        var value = api.World.Config?.GetString("bodyTemperatureResistance", "-5") ?? "-5";
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold)
            && double.IsFinite(threshold) ? Math.Clamp(threshold, -80, 50) : -5;
    }

    private static bool NeedsWaterCare(FrameworkState state, double now, double residue, double temperature)
        => WoundCare.NeedsWash(state, now, residue) || WaterScalding.CoolingWater(temperature)
            && state.Wounds.Any(w => w.WaterScald && w.ResidualHeat > 0);

    private void TickWaterTemperature(Session s, bool advancing, double dt)
    {
        if (!advancing || paused || settings.Config.Mode != "survival" || !settings.Config.EnableClinicalEffects
            || !OwnsPhysiology(s.Player.Entity) || dt is <= 0 or > 2) return;
        // Environment and bath contact are sampled once per second; no block scans per physiology substep.
        if (ServerSeconds - s.LastWaterTemperatureSample >= 1)
        {
            s.LastWaterTemperatureSample = ServerSeconds;
            s.ContactWaterTemperature = s.Environment is { WaterImmersionFraction: > 0 } e ? e.ContactTemperatureC : null;
            s.ContactWaterFraction = s.Environment?.WaterImmersionFraction ?? 0;
            if (ContactBath(s) is { Water: { VolumeL: >= 40 } water })
            {
                s.ContactWaterTemperature = water.TemperatureC;
                s.ContactWaterFraction = .75;
            }
        }
        var hadHeat = s.Framework.Wounds.Any(w => w.ResidualHeat > 0);
        var health = s.Framework.Vitals.Health;
        s.Framework = WaterScalding.Advance(frameworkKernel, s.Framework, s.State.ElapsedBioSeconds,
            s.ContactWaterTemperature, s.ContactWaterFraction, dt);
        if (!hadHeat && s.Framework.Wounds.Any(w => w.ResidualHeat > 0)) Notify(s, "water-scald-warning");
        if (s.Framework.Vitals.Health < health) CheckOwnDeath(s.Player.Entity);
    }
}
