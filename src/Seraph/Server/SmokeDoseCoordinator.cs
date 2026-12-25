using Seraph.Core.Framework;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    private MeasuredSmokeAdapter? smoke;
    private IGasTransport? gases;
    private void TickSmoke(Session session, bool advancing, double dt)
    {
        session.SmokeDamageThisTick = session.ClinicalDamageThisTick = 0;
        var entity = session.Player.Entity;
        var active = advancing && settings.Config.Mode == "survival" && settings.Config.EnableClinicalEffects
            && OwnsPhysiology(entity) && !paused;
        if (!active || !double.IsFinite(dt) || dt <= 0 || dt > .5)
        { smoke?.Ownership(entity, false); session.SmokeSampleElapsed = .25; session.SmokeSampleValid = false; return; }
        if (smoke is null)
        {
            smoke = new(api); // First active world tick: all optional ModSystems have started.
            gases = GasTransport.Create(api, Pollution, channel);
            if (diagnostics is not null) ReportRuntimeCompatibility();
        }
        session.SmokeSampleElapsed += dt;
        if (session.SmokeSampleElapsed >= .25)
        {
            session.SmokeSampleElapsed = 0;
            var ready = smoke.Ready;
            session.SmokeSampleValid = smoke.TrySample(entity, out session.SmokeConcentration);
            var local = scent?.Exposure(entity, !session.SmokeSampleValid) ?? default;
            session.InhaledFraction = 1 - ChemicalGasProtection(session);
            session.ChemicalExposure = local.Chemical;
            session.InFirepitSmoke = local.InSmoke;
            if (ready != smoke.Ready && diagnostics is not null) ReportRuntimeCompatibility();
        }
        var measured = session.SmokeSampleValid && smoke?.Ready == true && entity.Pos.Dimension == 0;
        smoke?.Ownership(entity, measured);
        // Preserve the clinical dose when Real Smoke cannot supply a measurement.
        // Firepit proximity only drives the lightweight exposure timer.
        if (measured)
        {
            var dose = SmokeInhalation.Advance(session.Framework.SmokeDose, session.SmokeConcentration * session.InhaledFraction,
                SmokeInhalation.Ventilation(Math.Max(session.ActivityPowerW, session.DemandPowerW))
                    * AdrenalineEffects.Ventilation(session.Framework), dt);
            session.Framework = session.Framework with { SmokeDose = dose };
            session.SmokeDamageThisTick = SmokeInhalation.DamagePerRealSecond(dose) * dt * settings.Config.ClinicalDamageMultiplier;
        }

        var inSmoke = measured ? session.SmokeConcentration > 0 : session.InFirepitSmoke;
        session.SmokeExposureSeconds = Math.Clamp(session.SmokeExposureSeconds + (inSmoke ? dt : -dt), 0, 180);
        // Smoke and irritant gas affect breathing, stamina and toxic burden through the
        // physiology framework. They never directly subtract food fullness.
    }

    private double ChemicalGasProtection(Session session)
    {
        var inventory = session.Player.InventoryManager?.GetOwnInventory(Vintagestory.API.Config.GlobalConstants.characterInvClassName);
        if (inventory is null) return 0;
        var protection = 0d;
        foreach (var slot in inventory)
        {
            var collectible = slot?.Itemstack?.Collectible;
            var code = collectible?.Code?.ToString();
            var path = collectible?.Code?.Path;
            if (path?.Contains("apron") == true) continue;
            if (code is not null) protection = Math.Max(protection, settings.Config.ChemicalGasProtectionByCode.GetValueOrDefault(code));
            protection = Math.Max(protection, EquipmentProtection(path));
        }
        return Math.Clamp(protection, 0, 1);
    }

    internal static double EquipmentProtection(string? path)
    {
        if (path is null || path.Contains("apron") || path.Contains("funeralmask")) return 0;
        if (path.Contains("reinforced") && path.Contains("leather") && path.Contains("mask")) return .60;
        return path is "clothes-face-miner" or "clothes-face-survivor" or "clothes-face-surgeon"
            or "clothes-face-surgeonhood" or "clothes-face-rotwalker"
            || path.StartsWith("clothes-face-") && path.Contains("mask")
            || path.Split('-').Any(p => p is "respirator" or "gasmask" or "facemask" or "mask") ? .35 : 0;
    }

    private void SettleSmokeInjury(Session session)
    {
        // Compare accepted amounts, not rates on different clocks. Calendar acceleration
        // can amplify other clinical injury, but never the measured real-time smoke dose.
        var extra = Math.Max(0, session.SmokeDamageThisTick - session.ClinicalDamageThisTick);
        session.SmokeDamageThisTick = 0;
        if (extra <= 0 || session.Deceased || !session.Player.Entity.Alive || session.Fault is not null
            || session.Framework.Downed.Active) return;
        session.Framework = session.Framework with { Vitals = session.Framework.Vitals.Change(-extra) };
        CheckOwnDeath(session.Player.Entity);
    }
}
