using HarmonyLib;
using Seraph.Application;
using Seraph.Core.Framework;
using Seraph.Core.State;
using Seraph.Core.Simulation;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;
using Seraph.World;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    private void NotifySleepDanger(Session s, BodyState body, FrameworkState frame)
    {
        if (!s.GroundSleeping && s.Player.Entity.MountedOn is not BlockEntityBed
            || s.Player.Entity.GetBehavior<EntityBehaviorTiredness>()?.IsSleeping != true) return;
        // Warn once for each newly appearing risk. Bed rest and the calendar keep running.
        var risks = SleepRisks(s, body, frame);
        var added = risks & ~s.SleepDangerMask;
        s.SleepDangerMask = risks;
        if (added == 0) return;
        s.Player.SendIngameError("vsslssmod-sleep-danger", L(s.Player, "sleep-danger-warning"));
    }

    internal void ObserveNativeSleep(EntityBehaviorTiredness tired)
    {
        if (paused || tired.entity.World?.Side != EnumAppSide.Server
            || tired.entity is not EntityPlayer { Player: IServerPlayer player } entity
            || !Current(player, out var s)) return;
        s.SleepTimeline.Observe(api.World.Calendar.TotalHours, tired.IsSleeping,
            tired.IsSleeping ? SleepingSurface(s) : new SleepSurface(1));
        if (!tired.IsSleeping)
        {
            s.SleepDangerMask = 0;
            s.ReportedSleepQuality = -1;
            s.WetWarning = SleepFactors.None;
            s.SleepNotice = null;
            if (sharedHours > 0 && !sessions.Values.Any(ManagedSleeper)) sharedHours = 0;
            if (entity.MountedOn is BlockEntityBed && OwnsPhysiology(entity) && StormBlocksSleep())
                WakeNotice(s, "sleep-storm");
        }
    }

    private const double SharedSleepHours = 8;
    private double sharedHours;
    private readonly SleepAllowance sleepAllowance = new();

    private double lastAllowanceHour = double.NaN;

    // Sample both sides of native vote transitions. A complete acceleration pulse can otherwise
    // start and end between two physiology ticks. Only the server clock contributes to the ledger.
    private void SettleSleepAllowance()
    {
        if (sleepClock is null || settings.Config.Mode != "survival" || paused || api.World.Calendar is not { } calendar) return;
        var now = calendar.TotalHours;
        if (double.IsFinite(lastAllowanceHour))
            sleepAllowance.Advance((now - lastAllowanceHour) * 24 / Math.Max(1, calendar.HoursPerDay), sleepClock.AllSleeping);
        lastAllowanceHour = now;
    }

    internal bool AllowsSleepBoost(ModSleeping clock)
    {
        if (!ReferenceEquals(clock, sleepClock) || settings.Config.Mode != "survival") return true;
        SettleSleepAllowance();
        return sleepAllowance.Available;
    }

    private bool ManagedSleeper(Session s) =>
        s.Player.Entity is { Alive: true } entity && !s.Deceased
        && (s.GroundSleeping || entity.MountedOn is BlockEntityBed)
        && OwnsPhysiology(entity) && entity.GetBehavior<EntityBehaviorTiredness>()?.IsSleeping == true;

    // Count the calendar interval once per server tick, after everyone's physiology has settled.
    // A player getting up pauses the round. Once everyone leaves, the next round starts fresh.
    private void AdvanceSharedSleep(double elapsedHours)
    {
        if (sleepClock is null || settings.Config.Mode != "survival") return;
        var hours = Math.Max(0, elapsedHours) * 24 / Math.Max(1, api.World.Calendar.HoursPerDay);
        SettleSleepAllowance();
        if (!sessions.Values.Any(ManagedSleeper))
        {
            sharedHours = 0;
            return;
        }
        var waiting = !sleepClock.AreAllPlayersSleeping();
        var notice = waiting ? "sleep-waiting" : !sleepAllowance.Available ? "sleep-no-boost" : "sleep-together";
        foreach (var s in sessions.Values)
        {
            if (s.SleepNotice == notice || !ManagedSleeper(s)) continue;
            var previous = s.SleepNotice;
            s.SleepNotice = notice;
            if (notice == "sleep-together" && previous == null) continue;
            s.Player.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup,
                L(s.Player, notice), EnumChatType.Notification);
        }
        if (waiting || !(hours > 0)) return;
        // Normal-speed rest still counts toward the same eight-hour shared wake-up.
        sharedHours += hours;
        if (sharedHours < SharedSleepHours) return;

        sharedHours = 0;
        foreach (var s in sessions.Values)
        {
            if (!ManagedSleeper(s)) continue;
            WakeNotice(s, "sleep-limit");
            if (s.GroundSleeping) ClearClosedEyeRest(s);
            else s.Player.Entity.TryUnmount();
        }
    }

    internal bool ManagedBed(BlockEntityBed bed) =>
        bed.MountedBy is EntityPlayer { Player: IServerPlayer player } entity && Current(player, out var s)
        && ReferenceEquals(s.Player.Entity, entity) && ReferenceEquals(entity.MountedOn, bed) && ManagedSleeper(s);

    private void ResetSleepTimeline(Session s)
    {
        var entity = s.Player.Entity;
        var sleeping = entity.GetBehavior<EntityBehaviorTiredness>()?.IsSleeping == true;
        s.SleepTimeline.Reset(sleeping, sleeping ? SleepingSurface(s) : new SleepSurface(1));
    }

    private void RestoreNativeTiredness(Session s)
    {
        if (!OwnsPhysiology(s.Player.Entity)
            || s.Player.Entity.GetBehavior<EntityBehaviorTiredness>() is not { } tired) return;
        // Earlier versions projected up to 24 points; vanilla caps at half a day.
        var value = tired.Tiredness;
        tired.Tiredness = float.IsFinite(value) ? Math.Clamp(value, 0, api.World.Calendar.HoursPerDay / 2) : 0;
    }

    internal void ResetCalendarBaseline()
    {
        Seraph.World.WorldCalendarTime.Reset(api.World);
        lastAllowanceHour = lastCalendarHours = double.NaN;
        calendarDelta = 0;
        foreach (var s in sessions.Values)
        {
            s.Scheduler.Reset();
            ResetSleepTimeline(s);
            ClearFlowWindow(s);
        }
    }

    private int SleepRisks(Session s, BodyState body, FrameworkState frame) =>
        (body.CoreTemperatureC < 35.5 ? 1 : 0)
        | (ClinicalEffects.HeatStress(frame, body, s.Profile) ? 2 : 0)
        | (body.BloodVolumeL(s.Profile) < s.Profile.ReferenceBloodVolumeL * .9 ? 4 : 0)
        | (Hydration.Stage(body, s.Profile) > 0 ? 8 : 0)
        | (frame.OxygenKnown && frame.OxygenAvailability < .1
            || s.Player.Entity.WatchedAttributes.GetTreeAttribute("oxygen")?.GetBool("hasair", true) == false ? 16 : 0)
        | (frame.Vitals.Health < s.Framework.Vitals.Health || settings.Config.EnableClinicalEffects
            && ClinicalEffects.DamagePerSecond(frame, body, s.Profile, true) > 0 ? 32 : 0);

    private Seraph.Network.BedRestSnapshot? ProjectBedRest(Session s)
    {
        // A tooltip is a read-only estimate, also useful in creative mode where physiology is frozen.
        if (s.Environment is null) return null;
        var conditions = SleepAt(s, s.Framework, s.State);
        var entity = s.Player.Entity;
        var survival = OwnsPhysiology(entity) && entity.Alive && !s.Deceased;
        // Read the latest authoritative decision. Snapshot generation must not query the weather or storm system.
        var status = (SleepAdmission)entity.WatchedAttributes.GetInt(BedRestProperties.AdmissionAttribute);
        // A preview is also sent outside survival. Only managed players replace the native gate.
        if (!survival) status = SleepAdmission.Vanilla;
        else if (conditions.Status != SleepAdmission.Ready) status = conditions.Status;
        else if (status == SleepAdmission.Vanilla) status = SleepAdmission.Waiting;
        return new() {
            EnvironmentEfficiency = conditions.Efficiency, TreatmentSupport = conditions.Support,
            SleepFactors = (int)conditions.Factors,
            FeelsLikeC = conditions.FeelsLikeC, AirExchange = conditions.AirExchange,
            EnvironmentBase = conditions.EnvironmentBase, BodyFactor = conditions.BodyFactor,
            SleepAdmission = (int)status,
            ClinicalBenefits = survival && settings.Config.EnableClinicalEffects,
            PressureRecoveryPerGameHour = 3600 * settings.Config.BedSleepPressureRecoveryMultiplier / settings.Config.SleepPressureRecoverySeconds,
            FatigueRecoveryPerGameHour = 3600 * (1 + Treatments.Relief(s.Framework, "fatigue") * .5)
                * NutrientInteractions.FatigueMultiplier(s.Framework.Nutrition)
                * RestFeedback.FatigueRecoveryMultiplier(s.State, s.Profile)
                * RestFeedback.AlcoholSleepRecoveryMultiplier(s.Framework.AlcoholBurden,
                    NativeStatInputs.Intoxication(s.Player.Entity))
                / settings.Config.FatigueSleepRecoverySeconds
        };
    }

    // All calendar batches consume the same clinical and dietary inputs.
    private StepInputs PrepareStepInputs(Session s, FrameworkState frame, BodyState body, bool sleeping, SleepSurface bed, double power, double seconds)
    {
        var diet = frame.Nutrition;
        var adrenalineActive = frame.AdrenalineLevel > 0 && frame.AdrenalineRemainingSeconds > 0;
        var renal = settings.Config.EnableClinicalEffects ? BloodCirculation.RenalSupport(frame, body, s.Profile, seconds, settings.Config.Circulation) : 0;
        return new() {
            EnergyDemandMultiplier = NativeStatInputs.PhysiologyMultiplier(s.Player.Entity, "hungerrate"),
            HealingMultiplier = NativeStatInputs.PhysiologyMultiplier(s.Player.Entity, "healingeffectivness"),
            HeatAdaptation = frame.HeatAdaptation, ColdAdaptation = frame.ColdAdaptation,
            RenalSupport = renal, BasalMetabolismMultiplier = (sleeping ? .75 : IsSeatedRest(s) || s.ClosedEyeRest != ClosedEyeRestMode.None ? .85 : 1)
                * (1 + (settings.Config.Circulation.RenalBasalMultiplier - 1) * renal),
            DigestionGPerHour = settings.Config.DigestionGPerGameHour, Digestion = settings.Config.Digestion,
            Nutrition = diet, BowelTransitRoomG = Math.Max(0, BowelSettlement.MaximumPendingG - s.Interactions.PendingBowelUnits),
            ActivityPowerW = power * (adrenalineActive ? 2 : 1), IsSleeping = sleeping, IsResting = !sleeping && (IsSeatedRest(s) || s.ClosedEyeRest != ClosedEyeRestMode.None), BedQuality = bed.Quality,
            SleepQuality = sleeping ? SleepAt(s, frame, body, sleeping: true).WithBedding(bed).Quality(bed.Quality) : 0,
            SleepPressureRiseSeconds = settings.Config.SleepPressureRiseSeconds,
            SleepPressureRecoverySeconds = settings.Config.SleepPressureRecoverySeconds
                / (sleeping ? settings.Config.BedSleepPressureRecoveryMultiplier : 1),
            BleedLps = ClinicalBleeding(s, frame, body.ElapsedBioSeconds),
            MuscleProteinAvailableG = diet.Get("protein").Known ? diet.Get("protein").Reserve : 0,
            MuscleRecoverySupport = NutrientInteractions.Support(diet, "electrolytes")
                * (1 - frame.Fatigue * .5) * (1 - frame.Pain),
            DigestionEfficiency = settings.Config.EnableClinicalEffects ? BodyFunctionResolver.Digestion(frame, body, s.Profile) : 1,
            WaterAbsorptionEfficiency = settings.Config.EnableClinicalEffects ? BodyFunctionResolver.WaterAbsorption(frame) : 1,
            FeverTemperatureRiseC = settings.Config.EnableClinicalEffects ? DiseaseSyndromes.FeverSetpointC(frame) - 37 : 0,
            EntericWaterLossLps = settings.Config.EnableClinicalEffects
                ? ClinicalEffects.EntericWaterLossLPerGameHour(frame, settings.Config.EntericWaterLossLPerHour) / 3600 : 0
        };
    }

    private static NutritionState SettleNutrition(NutritionState diet, BodyState before, StepResult step, double seconds, double bowelTransitRoomG)
    {
        return step.Nutrition ?? throw new InvalidOperationException("Calendar settlement requires the shared digestion result.");
    }

    private WoundRecoveryResult SettleClinicalStep(Session s, FrameworkState before, FrameworkState proposed,
        BodyState body, StepInputs inputs, double seconds, BodyState previousBody, SimulationDiagnostics flows, double bowelSpaceG, EnvironmentSample boundary)
    {
        proposed = AdrenalineEffects.AdvanceGameTimeCooldown(proposed, seconds);
        proposed = proposed with { Vitals = proposed.Vitals.WithNutrition(proposed.Nutrition, body, s.Profile)
            .WithExternalMaximum(NativeStatInputs.ExternalHealth(s.Player.Entity)) };
        if (settings.Config.EnableClinicalEffects)
        {
            var syndromes = DiseaseSyndromes.Settle(proposed, body, s.Profile, flows.EntericWaterLossL, seconds, settings.Config.DiseaseExposure);
            proposed = syndromes.State; body = syndromes.Body;
        }
        var damage = settings.Config.Mode == "survival" && settings.Config.EnableClinicalEffects
            ? ClinicalEffects.DamagePerSecond(proposed, body, s.Profile, capabilities.MayWrite(Capability.ThermalDamage))
                * settings.Config.ClinicalDamageMultiplier / CalendarTimeScheduler.DefaultCalendarRate : 0;
        if (settings.Config.EnableClinicalEffects && proposed.Syndromes.Sepsis && settings.Config.Mode == "survival")
            damage = Math.Max(damage, settings.Config.DiseaseExposure.SepsisHpPerTenGameMinutes / 600 * settings.Config.ClinicalDamageMultiplier);
        var (syndromeFrame, syndromeTransit) = settings.Config.EnableClinicalEffects
            ? DiseaseSyndromes.Transit(proposed, seconds, bowelSpaceG) : (proposed, 0d);
        proposed = syndromeFrame;
        var recovery = WoundRecovery.Settle(before, proposed, body, s.Profile, seconds,
            damage == 0 && inputs.BleedLps == 0 && ClinicalEffects.EntericBurden(proposed) == 0
                && Hydration.Stage(body, s.Profile) == 0, inputs.HealingMultiplier);
        if (settings.Config.EnableClinicalEffects)
        {
            var filteredPoints = Math.Max(0, proposed.Nutrition.FilteredMicroPoints - before.Nutrition.FilteredMicroPoints);
            var waterWaste = Math.Max(0, proposed.Nutrition.AbsorbedWaterWasteMl - before.Nutrition.AbsorbedWaterWasteMl);
            recovery = recovery with { State = recovery.State with { Blood = recovery.State.Blood with {
                WasteMl = Math.Min(1e9, recovery.State.Blood.WasteMl + filteredPoints * 15 + waterWaste) } } };
            var circulation = BloodCirculation.Settle(recovery.State, previousBody, recovery.Body, s.Profile, flows,
                recovery.ProteinG, seconds, Math.Max(0, bowelSpaceG - syndromeTransit), true,
                settings.Config.Circulation, inputs.RenalSupport, inputs.IsSleeping ? 1 : s.RestFraction,
                realTimeExercise: true, sleeping: inputs.IsSleeping, sleepQuality: inputs.SleepQuality);
            recovery = recovery with { State = circulation.State, Body = circulation.Body,
                EnergyKJ = recovery.EnergyKJ + circulation.EnergyKJ, BowelG = Math.Min(bowelSpaceG, circulation.BowelG + syndromeTransit) };
        }
        var materials = DietaryMetabolism.FinishMaterials(recovery.State.Nutrition, recovery.Body, s.Profile,
            seconds, inputs.IsSleeping ? inputs.SleepQuality : inputs.IsResting ? .35 : 0,
            inputs.MuscleRecoverySupport, 1, flows.ConversionHeatJ / 1000);
        var materialHeatJ = (materials.Body.CoreTemperatureC - recovery.Body.CoreTemperatureC) * s.Profile.CoreHeatCapacityJPerK;
        s.Thermal = s.Thermal with { HeatInJ = s.Thermal.HeatInJ + materialHeatJ };
        if (materials.Body.CoreTemperatureC > previousBody.CoreTemperatureC)
            s.LastWarming = (materials.Body.ElapsedBioSeconds, flows, boundary, previousBody.SkinTemperatureC,
                inputs.FeverTemperatureRiseC, flows.ConversionHeatJ + Math.Max(0, materialHeatJ - materials.GrowthEnergyKJ * 1000),
                materials.GrowthEnergyKJ * 1000 + flows.MuscleGrowthEnergyJ);
        recovery = recovery with { State = recovery.State with { Nutrition = materials.Nutrition },
            Body = materials.Body with { ElectrolyteBalance = materials.Nutrition.Get("electrolytes").Reserve / Nutrients.All[Nutrients.IndexOf("electrolytes")].Maximum },
            EnergyKJ = recovery.EnergyKJ + materials.GrowthEnergyKJ };
        if (settings.Config.EnableClinicalEffects)
        {
            // Same accepted recovery fuel split used by the public flow ledger. Never use
            // net body deltas: incoming protein can replenish glycogen during this step.
            var recoveryGlycogen = Math.Min(body.GlycogenEnergyKJ, recovery.EnergyKJ);
            var level = Ketosis.Advance(before.Clinical.Ketosis,
                Math.Clamp(recovery.Body.GlycogenEnergyKJ / s.Profile.GlycogenCapacityKJ, 0, 1),
                flows.GlycogenConsumedKJ + recoveryGlycogen,
                flows.FatConsumedKJ + recovery.EnergyKJ - recoveryGlycogen, flows.MuscleFuelKJ, seconds);
            recovery = recovery with { State = recovery.State with { Clinical = recovery.State.Clinical with { Ketosis = level } } };
        }
        if (damage > 0 && !proposed.Downed.Active) s.ClinicalDamageThisTick += damage * seconds;
        return damage > 0 && !proposed.Downed.Active ? recovery with { State = recovery.State with {
            Vitals = recovery.State.Vitals.Change(-damage * seconds) } } : recovery;
    }

}

/// <summary>Observes sleep transitions and defers the vanilla bed timeout during shared sleep.</summary>
internal sealed class NativeCalendarBridge : IDisposable
{
    private readonly Harmony harmony = new("vsslssmod.calendar");
    private static ServerCoordinator? coordinator;
    internal NativeCalendarBridge(ServerCoordinator server)
    {
        coordinator = server;
        foreach (var name in new[] { "cmdTimeSet", "cmdTimeAdd", "cmdTimeSetMonth" })
            harmony.Patch(AccessTools.Method(AccessTools.TypeByName("Vintagestory.Server.CmdTime"), name),
                postfix: new(typeof(NativeCalendarBridge), nameof(Adjusted)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockBed), nameof(BlockBed.OnBlockInteractStart)),
            prefix: new(typeof(NativeCalendarBridge), nameof(RefreshBedAdmission)));
        harmony.Patch(AccessTools.PropertySetter(typeof(EntityBehaviorTiredness), nameof(EntityBehaviorTiredness.IsSleeping)),
            postfix: new(typeof(NativeCalendarBridge), nameof(SleepChanged)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockEntityBed), "RestPlayer"),
            prefix: new(typeof(NativeCalendarBridge), nameof(ProtectSharedSleep)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(ModSleeping), "ServerSlowTick"),
            transpiler: new(typeof(NativeCalendarBridge), nameof(LimitBoostVote)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(ModSleeping), nameof(ModSleeping.WakeAllPlayers)),
            postfix: new(typeof(NativeCalendarBridge), nameof(WakeGroundSleepers)));
    }
    // Only gate the vote used to broadcast acceleration. Other callers still see the actual sleepers.
    private static IEnumerable<CodeInstruction> LimitBoostVote(IEnumerable<CodeInstruction> instructions)
    {
        var vote = AccessTools.Method(typeof(ModSleeping), nameof(ModSleeping.AreAllPlayersSleeping));
        foreach (var instruction in instructions)
            yield return instruction.Calls(vote)
                ? CodeInstruction.Call(typeof(NativeCalendarBridge), nameof(BoostVote)).MoveLabelsFrom(instruction)
                : instruction;
    }
    private static bool BoostVote(ModSleeping clock) =>
        coordinator?.AllowsSleepBoost(clock) != false && clock.AreAllPlayersSleeping();

    // Reset only the native fatigue timer baseline. ProjectSleep still enforces storm rules.
    private static void ProtectSharedSleep(BlockEntityBed __instance, ref double ___hoursTotal)
    {
        if (coordinator?.ManagedBed(__instance) == true) ___hoursTotal = __instance.Api.World.Calendar.TotalHours;
    }
    private static void RefreshBedAdmission(IPlayer __1)
    {
        if (__1 is IServerPlayer serverPlayer && __1.Entity.World?.Side == EnumAppSide.Server)
            coordinator?.RefreshBedSleepAdmission(serverPlayer);
    }
    private static void Adjusted() => coordinator?.ResetCalendarBaseline();
    private static void SleepChanged(EntityBehaviorTiredness __instance) => coordinator?.ObserveNativeSleep(__instance);
    private static void WakeGroundSleepers(ModSleeping __instance, ICoreAPI ___api)
    {
        if (___api.Side == EnumAppSide.Server) coordinator?.WakeGroundSleepers();
    }
    public void Dispose() { harmony.UnpatchAll("vsslssmod.calendar"); coordinator = null; }
}
