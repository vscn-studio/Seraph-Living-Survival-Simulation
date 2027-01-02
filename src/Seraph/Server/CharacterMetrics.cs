using Seraph.Core.Framework;
using Seraph.Network;
using Seraph.Core.State;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    private static PanelMetric Metric(string key, double? value = null, string unit = "", double maximum = 0,
        double minimum = 0, string text = "", string detail = "") => new() {
        Key = key, Available = value is { } v && double.IsFinite(v) || text.Length > 0,
        Value = value is { } n && double.IsFinite(n) ? n : 0, Unit = unit,
        Maximum = maximum, Minimum = minimum, Bar = maximum > minimum, Text = text, Detail = detail
    };

    private PanelMetric[] StatusMetrics(Session s) => BuildStatusMetrics(s, HudGauges(s));

    private PanelMetric[] BuildStatusMetrics(Session s, HudGauge[] gauges, bool details = true)
    {
        var health = gauges.First(g => g.Key == "health");
        var oxygen = gauges.First(g => g.Key == "oxygen");
        string waterDetail = "", toxicityDetail = "", wasteDetail = "", fuelDetail = "";
        if (details)
        {
            var flows = s.Flows;
            var flowState = s.PhysiologyAdvancing ? "" : L(s.Player, "flow-paused");
            waterDetail = flowState + L(s.Player, "flow-water", flows.Hourly(flows.AbsorbedWaterL * 1000), flows.Hourly(flows.LostWaterL * 1000));
            toxicityDetail = L(s.Player, "blood-toxicity-detail",
                Number(s.Framework.Blood.WasteMl / BloodCirculation.WasteCapacityMl(s.State, s.Profile) * 100, "0.0"),
                Number(s.Framework.Blood.WasteMl, "0.0"), Number(BloodCirculation.WasteCapacityMl(s.State, s.Profile), "0.0"),
                Number(s.Framework.Blood.Toxicity * 100, "0.0"));
            wasteDetail = flowState + L(s.Player, "flow-waste", flows.Hourly(flows.WasteProducedMl), flows.Hourly(flows.WasteClearedMl))
                + "\n" + toxicityDetail;
            fuelDetail = flowState + L(s.Player, "flow-fuel", flows.Hourly(flows.GlycogenKJ) / 4.184,
                flows.Hourly(flows.FatKJ) / 4.184, flows.Hourly(flows.MuscleKJ) / 4.184);
        }
        return [
            Metric("bleeding", ClinicalBleeding(s) * 60000, "mL/min"),
            Metric("health", health.Available ? health.Value : null, maximum: health.Maximum),
            Metric("stamina", s.Framework.Stamina * 100, maximum: 100,
                detail: !details ? "" : L(s.Player, "activity-" + s.MovementActivity.ToString().ToLowerInvariant()) + " · "
                    + L(s.Player, "recovery-stage-" + s.Framework.ExertionRecoveryStage.ToString().ToLowerInvariant())
                    + "\n" + L(s.Player, "stamina-net-rate", s.ActivityRateStamina * 100)
                    + "\n" + L(s.Player, "stamina-nutrition-bonus", NutrientInteractions.StaminaBonus(s.Framework.Nutrition) * 100)),
            Metric("fatigue", s.Framework.Fatigue * 100, maximum: 100),
            Metric("pain", s.Framework.Pain * 100, maximum: 100, detail: !details ? "" : L(s.Player, "pain-exercise-detail",
                s.Framework.MuscleSoreness * 100)),
            Metric("bodywater", ReserveDisplay.HydrationG(s.State, s.Profile), "g", ReserveDisplay.HydrationCapacityG, detail: waterDetail),
            Metric("blood", s.State.BloodVolumeL(s.Profile), "L", s.Profile.ReferenceBloodVolumeL),
            Metric("lactate", s.Framework.Blood.LactateG, "g", BloodCirculation.LactateCapacityG(s.State, s.Profile)),
            Metric("bloodwaste", s.Framework.Blood.WasteMl, "mL", BloodCirculation.WasteCapacityMl(s.State, s.Profile), detail: wasteDetail),
            Metric("bloodtoxicity", s.Framework.Blood.Toxicity * 100, maximum: 100, detail: toxicityDetail),
            Metric("bloodregen", s.Framework.Blood.RegenerationMlPerGameHour, "mL/h"),
            Metric("bloodfiltration", BloodCirculation.Filtration(s.Framework, s.State, s.Profile) * 100, maximum: 100),
            Metric("bloodclearance", s.Framework.Blood.FiltrationMlPerGameHour, "mL/h"),
            Metric("heartrate", AdrenalineEffects.HeartRate(s.Framework), "bpm"),
            Metric("breathrate", s.Framework.BreathDemandPerMinute, "min⁻¹"),
            Metric("bloodglucose", s.Framework.Clinical.BloodGlucoseMmol, "mmol/L", 15),
            Metric("whitecells", s.Framework.Clinical.WhiteCellReserve * 100, "%", 100),
            Metric("ketosis", s.Framework.Clinical.Ketosis * 100, "%", 100, detail: !details ? "" : L(s.Player, "effect-help-ketosis")),
            Metric("renalfiltration", s.State.RenalFiltrationMlPerGameHour, "mL/h"),
            Metric("oxygen", oxygen.Available ? ReserveDisplay.Score(oxygen.Value, oxygen.Maximum) : null, maximum: 100),
            Metric("bowel", s.Interactions.BowelUnits, "g", BowelSettlement.CapacityG),
            Metric("sleeppressure", s.State.SleepPressure * 100, maximum: 100,
                detail: !details ? "" : L(s.Player, "sleep-debt-detail", s.Framework.SleepDebt * 100)
                    + TeaDetail(s)),
            Metric("musclemass", s.State.MuscleMassG / 1000, "kg", s.Profile.MuscleMassMaxG / 1000,
                detail: !details ? "" : L(s.Player, "muscle-range", s.Profile.InitialMuscleMassG / 1000, s.State.MuscleTrainingStimulus * 100)),
            Metric("energybasal", s.HasEnergySnapshot ? s.EnergyBasalKcalPerGameHour : null, "kcal/h"),
            Metric("energycold", s.HasEnergySnapshot ? s.EnergyColdKcalPerGameHour : null, "kcal/h"),
            Metric("energyactivity", s.HasEnergySnapshot ? s.EnergyActivityKcalPerGameHour : null, "kcal/h"),
            Metric("energyrecovery", s.HasEnergySnapshot ? s.EnergyRecoveryKcalPerGameHour : null, "kcal/h"),
            Metric("energytotal", s.HasEnergySnapshot ? s.EnergyTotalKcalPerGameHour : null, "kcal/h", detail: fuelDetail)
        ];
    }

    private PanelMetric[] FunctionMetrics(Session s) => ProjectFunctionMetrics(s, RecoveryMetrics(s), true);

    // Seraph Civilization Patches appends skill rows to this exact two-argument
    // builder. Both compact and detailed snapshots must pass through its postfix.
    private PanelMetric[] BuildFunctionMetrics(Session s, PanelMetric[] recoveryMetrics)
    {
        var f = EffectiveFunctions(s);
        var eyesClosed = EyesClosed(s);
        static PanelMetric Function(string key, double value) => Metric(key, value * 100, "%",
            text: (value * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%");
        return [
            Function("consciousness", f.Consciousness),
            Function("mobility", NativeStatInputs.Multiplier(s.Player.Entity, "walkspeed")),
            Function("respiratory", f.RespiratoryCapacity),
            Function("circulation", f.Circulation),
            Function("digestion", f.Digestion),
            Function("immunity", f.Immunity),
            Function("manipulation", f.Manipulation),
            Function("jump", NativeInjuryActionBridge.AppliedJumpMultiplier(f.Jump, JumpAllowed(s))),
            Function("filtration", f.Filtration),
            Function("dodge", eyesClosed ? 0 : f.Dodge),
            Function("dodgefront", eyesClosed ? 0 : CombatFunctions.FacingDodge(f.Dodge, 1)),
            Function("dodgeback", eyesClosed ? 0 : CombatFunctions.FacingDodge(f.Dodge, -1)),
            Function("fatprotection", f.FatDamageReduction),
            Function("musclemelee", f.MuscleMeleeBonus),
            recoveryMetrics.First(m => m.Key == "healingrate")
        ];
    }

    private PanelMetric[] ProjectFunctionMetrics(Session s, PanelMetric[] recoveryMetrics, bool details)
    {
        var metrics = BuildFunctionMetrics(s, recoveryMetrics);
        if (!details) return metrics;
        var f = EffectiveFunctions(s);
        var dodgeReason = EyesClosed(s) ? "closed-eyes" : "normal";
        string Reason(string reason) => L(s.Player, "function-reason-" + reason);
        foreach (var metric in metrics)
        {
            metric.Detail = metric.Key switch {
                "consciousness" => Reason(f.ConsciousnessReason),
                "mobility" => MobilityDetail(s, f, metric.Value),
                "respiratory" => Reason(f.RespiratoryReason),
                "circulation" => Reason(f.CirculationReason),
                "digestion" => Reason(f.DigestionReason),
                "immunity" => Reason(f.ImmunityReason),
                "manipulation" => Reason(f.ManipulationReason),
                "jump" => Reason(metric.Value < 100 ? f.JumpReason : "normal"),
                "filtration" or "fatprotection" or "musclemelee" => Reason("normal"),
                "dodge" or "dodgefront" or "dodgeback" => Reason(dodgeReason),
                _ => metric.Detail
            };
            if (metric.Key == "jump" && s.SprintExhausted)
                metric.Detail = (f.CanJump ? "" : metric.Detail + "\n")
                    + L(s.Player, "jump-exhausted-detail", s.JumpCooldownRemaining, settings.Config.Exertion.UnlockStamina * 100);
        }
        return metrics;
    }

    private string MobilityDetail(Session s, BodyFunctions functions, double combinedPercent)
    {
        var entity = s.Player.Entity;
        var factors = functions.MobilityFactors;
        var lines = new List<string> { L(s.Player, "mobility-body-detail", functions.Mobility * 100) };
        if (factors.Limit < 1)
        {
            var cause = functions.MobilityReason == "composition"
                ? L(s.Player, "mobility-fat-detail", s.State.FatEnergyKJ / (DietaryMetabolism.FatKJPerG * 1000),
                    BodyFunctionResolver.FatLimitStartKg)
                : L(s.Player, "function-reason-" + functions.MobilityReason);
            lines.Add(L(s.Player, "mobility-limit-detail", cause, factors.Limit * 100));
        }
        void Modifier(string reason, double factor)
        {
            if (factor != 1)
                lines.Add(L(s.Player, "mobility-factor-detail", L(s.Player, "function-reason-" + reason), factor));
        }
        Modifier("muscle", factors.Muscle);
        Modifier("bcomplex", factors.BComplex);
        Modifier("glycogen", factors.Glycogen);
        Modifier("adrenaline", factors.Adrenaline);
        foreach (var (source, value, weight) in NativeStatInputs.Sources(entity.Stats, "walkspeed"))
        {
            if (value == 0) continue;
            var label = L(s.Player, NativeStatInputs.SourceLabel(source));
            lines.Add(weight == 1 ? L(s.Player, "mobility-points-detail", label, value * 100)
                : L(s.Player, "mobility-source-detail", label, value * 100, weight));
        }
        lines.Add(L(s.Player, "mobility-combined-detail", combinedPercent));
        return string.Join("\n", lines);
    }

    // Environmental and personal thermal metrics share the existing append-only network list.
    private PanelMetric[] TemperatureMetrics(Session s) =>
        BuildTemperatureMetrics(s, s.Environment is { } boundary ? s.Kernel.EquivalentTemperatureC(boundary) : null);

    private PanelMetric[] BuildTemperatureMetrics(Session s, double? feelsLike, bool details = true)
    {
        var t = s.Thermal;
        double? Rate(double value) => t.Seconds > 0 ? value : null;
        return [
            Metric("airtemp", s.Environment?.AirTemperatureC, "°C"),
            Metric("humidity", s.Environment?.RelativeHumidity * 100, "%"),
            Metric("wind", s.Environment?.WindSpeedMps, "m/s"),
            Metric("roomheat", s.Environment?.RoomHeatDeltaC, "°C"),
            Metric("ventilation", s.Environment?.RoomVentilation * 100, "%"),
            Metric("airpollution", s.Environment?.AirPollution * 100, "%", detail: !details ? "" : PollutionDetail(s, air: true)),
            Metric("environmentalcontamination", s.Environment?.EnvironmentalContamination * 100, "%", detail: !details ? "" : PollutionDetail(s, air: false)),
            Metric("coretemp", s.State.CoreTemperatureC, "°C", detail: !details ? "" : CoreWarmingDetail(s)),
            Metric("skintemp", s.State.SkinTemperatureC, "°C"),
            Metric("feelslike", feelsLike, "°C"),
            Metric("radianttemp", s.Environment?.RadiantTemperatureC, "°C"),
            Metric("feversetpoint", DiseaseSyndromes.FeverSetpointC(s.Framework), "°C"),
            ClothingMetric(s, details),
            Metric("wetness", s.Player.Entity.WatchedAttributes.TryGetFloat("wetness") is { } wet ? wet * 100 : null, "%"),
            Metric("heatproduction", Rate(t.HeatInW * 3600 / 4184), "kcal/h"),
            Metric("heatloss", Rate(t.HeatOutW * 3600 / 4184), "kcal/h"),
            Metric("heatbalance", Rate(t.NetW * 3600 / 4184), "kcal/h"),
            Metric("sweat", Rate(t.SweatLPerGameHour), "L/h"),
            Metric("shivering", Rate(t.ShiveringW * 3600 / 4184), "kcal/h"),
            Metric("sweatdebt", s.State.SweatDebtL, "L"),
            Metric("heatadaptation", s.Framework.HeatAdaptation * 15, "%"),
            Metric("coldadaptation", s.Framework.ColdAdaptation * 10, "%")
        ];
    }

    private static string CoreWarmingDetail(Session s)
    {
        var currentSun = s.Environment is { } current
            ? L(s.Player, "warming-current-sun", Math.Round(current.AbsorbedSolarPowerW)) + "\n" : "";
        if (s.LastWarming is not { } sample) return currentSun + L(s.Player, "warming-none");
        var d = sample.Flows;
        var age = Math.Max(0, s.State.ElapsedBioSeconds - sample.At);
        var lines = new List<string> { age < 1 ? L(s.Player, "warming-latest")
            : L(s.Player, "warming-ago", Math.Ceiling(age / 60)) };
        var sources = new[] { ("activity", d.ActivityEnergyJ - d.ExternalWorkJ), ("meal", sample.MealJ),
            ("shiver", d.ShiveringEnergyJ), ("recovery", sample.RecoveryJ), ("basal", d.BasalEnergyJ) };
        foreach (var (key, joules) in sources.Where(p => p.Item2 >= d.AcceptedBioSeconds && p.Item2 > 0)
            .OrderByDescending(p => p.Item2))
            lines.Add(L(s.Player, "warming-" + key, Math.Round(joules / d.AcceptedBioSeconds)));
        var env = sample.Boundary;
        if (sample.FeverRise > 0) lines.Add(L(s.Player, "warming-fever"));
        if (env.WaterImmersionFraction < 1)
        {
            if (env.AbsorbedSolarPowerW >= 1) lines.Add(L(s.Player, "warming-sun"));
            if (env.RadiantTemperatureC > env.AirTemperatureC + .5) lines.Add(L(s.Player, "warming-radiant"));
            if (env.AirTemperatureC > sample.SkinC) lines.Add(L(s.Player, "warming-air"));
            if (env.ClothingInsulationClo > 0 && d.DryHeatOutJ > 0) lines.Add(L(s.Player, "warming-clothing"));
        }
        if (d.ContactHeatOutJ < 0) lines.Add(L(s.Player, "warming-contact"));
        return currentSun + string.Join("\n", lines);
    }

    private PanelMetric ClothingMetric(Session s, bool details)
    {
        if (s.Environment is not { } environment) return Metric("clothing");
        var clothed = s.Kernel.DryHeatPowerW(s.State.SkinTemperatureC, environment);
        var bare = s.Kernel.DryHeatPowerW(s.State.SkinTemperatureC, environment with { ClothingInsulationClo = 0 });
        // A loss reduction is meaningful only while both boundaries lose heat.
        // In hot environments clothing can also slow heat gain; do not call that cooling.
        var losingHeat = clothed is >= 0 && bare is > 0;
        return Metric("clothing",
            text: losingHeat ? L(s.Player, "clothing-insulation-value", Math.Clamp(100 * (1 - clothed!.Value / bare!.Value), 0, 100)) : L(s.Player, "clothing-no-outward-loss"),
            detail: !details ? "" : L(s.Player, "clothing-physical-detail", environment.ClothingInsulationClo) + "\n" + (losingHeat ? L(s.Player, "clothing-heat-comparison", bare!.Value * 3600 / 4184, clothed!.Value * 3600 / 4184)
                : L(s.Player, "clothing-heat-no-loss")));
    }

    private PanelMetric[] RecoveryMetrics(Session s) => BuildRecoveryMetrics(s, true, null);

    private PanelMetric[] BuildRecoveryMetrics(Session s, bool details, ClinicalEffect[]? effects)
    {
        var frame = s.Framework;
        if (frame.TreatmentClockBioSeconds != s.State.ElapsedBioSeconds)
        {
            frame = frame with { TreatmentClockBioSeconds = s.State.ElapsedBioSeconds };
            effects = null; // Active treatments can change at the projection time.
        }
        effects ??= ClinicalEffects.Evaluate(frame, s.State, s.Profile);
        var resting = IsSeatedRest(s) || s.ClosedEyeRest != ClosedEyeRestMode.None
            || s.Player.Entity.WatchedAttributes.GetTreeAttribute("tiredness")?.GetInt("isSleeping") > 0;
        var wounds = frame.Wounds.Where(w => w.Healing < 1).ToArray();
        // With no wound, explicitly project the untreated new-wound rate at the current posture.
        var rates = frameworkKernel.WoundHealingRates(frame, wounds, s.State, s.Profile, resting,
            NativeStatInputs.PhysiologyMultiplier(s.Player.Entity, "healingeffectivness"));
        var healing = rates.Max * 360000 - rates.Min * 360000 < .005 ? L(s.Player, "healing-rate-value", rates.First * 360000)
            : L(s.Player, "healing-rate-range", rates.Min * 360000, rates.Max * 360000);
        var care = "";
        if (details)
        {
            care = L(s.Player, wounds.Length == 0 ? "healing-rate-new-wound" : "healing-rate-existing");
            foreach (var treatment in Treatments.Active(frame))
                if (treatment.Definition.Id is "horsetail-tincture" or "horsetail-poultice")
                    care += "\n" + L(s.Player, "care-" + treatment.Definition.Id,
                        (treatment.EndsBioSeconds - frame.TreatmentClockBioSeconds) / 60);
        }
        return [
            Metric("dirtiness", frame.Dirtiness * 100, "%", detail: !details ? "" : DirtinessDetail(s)),
            Metric("immune", frame.ImmuneReserve * 100, "%"),
            Metric("immunesystem", ImmuneSystem.Effective(frame) * 100, "%"),
            Metric("healingrate", text: healing, detail: care),
            .. effects
                .Where(e => e.Id is "fever" or "food-poisoning" or "dysentery" or "sepsis" or "insect-carrier" or "renal-hyperactivity" or "smoke-inhalation"
                    or "water-scald" or "cold-stomach" or "hot-stomach" or "fishbone")
                .Select(e => Metric("syndrome-" + e.Id, text: L(s.Player, "syndrome-row", L(s.Player, "effect-" + e.Id), e.Severity * 100),
                    detail: !details ? "" : DescribeSyndrome(s, frame, e.Id))),
            .. wounds.OrderByDescending(w => w.EventSequence).Select(w => Metric("wound-" + w.EventSequence,
                text: L(s.Player, "wound-status-row",
                    L(s.Player, "body-region-" + (Anatomy.Known(w.Region) ? w.Region : "general")),
                    L(s.Player, "character-wound-" + w.Kind.ToString().ToLowerInvariant()), BodyFunctionResolver.Remaining(w) * 100),
                detail: !details ? "" : L(s.Player, "wound-status-detail", w.Healing * 100,
                    ClinicalBleeding(s, frame with { Wounds = [w] }) * 60000))),
            .. frame.Diseases.Select(d => Metric("disease-" + d.Pathogen,
                text: L(s.Player, "disease-row", L(s.Player, "effect-" + d.Pathogen),
                    L(s.Player, "disease-phase-" + d.Phase.ToString().ToLowerInvariant()), Treatments.Burden(frame, d) * 100),
                detail: !details ? "" : L(s.Player, d.Phase == DiseasePhase.Exposed ? "disease-exposure-recent" : "disease-exposure-recorded",
                    ExposureSummary(s.Player, d)) + "\n" + DescribeDisease(s, d)))
        ];
    }

    private string DescribeSyndrome(Session s, FrameworkState frame, string id)
    {
        var source = SyndromeSource(s, frame, id) + "\n";
        if (id == "insect-carrier")
            return source + L(s.Player, "vector-hours", frame.Syndromes.VectorHours, settings.Config.DiseaseExposure.VectorMaturationGameHours);
        var detail = source + L(s.Player, "effect-help-" + id);
        if (id == "smoke-inhalation")
            detail += "\n" + L(s.Player, "smoke-dose-detail", Number(frame.SmokeDose, "0.0"),
                s.SmokeSampleValid ? Number(s.SmokeConcentration, "0.00") : "?",
                Number(SmokeInhalation.Ventilation(Math.Max(s.ActivityPowerW, s.DemandPowerW)), "0.0"));
        return detail;
    }

    private string DescribeDisease(Session s, DiseaseState d)
    {
        if (d.Phase == DiseasePhase.Exposed)
            return L(s.Player, "disease-exposure-detail", L(s.Player, "effect-" + d.Pathogen), d.CumulativeHazard);
        var estimate = 0d;
        if (DiseaseDefinitions.TryGetValue(d.Pathogen, out var def))
        {
            var incubation = ImmuneSystem.Duration(s.Framework, def, DiseasePhase.Incubating);
            var symptoms = ImmuneSystem.Duration(s.Framework, def, DiseasePhase.Symptomatic);
            var recovery = ImmuneSystem.Duration(s.Framework, def, DiseasePhase.Recovering);
            estimate = d.Phase switch {
                DiseasePhase.Incubating => incubation - d.PhaseSeconds + symptoms + recovery,
                DiseasePhase.Symptomatic => symptoms - d.PhaseSeconds + recovery,
                _ => recovery - d.PhaseSeconds
            };
        }
        return L(s.Player, "disease-recovery-short", Math.Max(0, estimate) / Treatments.Speed(s.Framework, d.Pathogen) / 3600);
    }

    private StatusIconSnapshot[] StatusIcons(Session s) => BuildStatusIcons(s, ClinicalProjection(s));

    private StatusIconSnapshot[] BuildStatusIcons(Session s, ClinicalEffectSnapshot[] clinicalEffects)
    {
        var sleepBand = s.State.SleepPressure switch { >= .95 => "extreme", >= .85 => "high", >= .7 => "moderate", _ => "normal" };
        var bComplex = KnownBurden(s, "bcomplex");
        var vitaminA = KnownBurden(s, "a");
        var vitaminC = KnownBurden(s, "c");
        var scentActive = scent?.HasScent(s.Player) == true;
        var nearbyBait = scent?.HasNearbyBait(s.Player) == true;
        StatusIconSnapshot ClinicalIcon(string key)
        {
            var icon = new StatusIconSnapshot { Key = key, Available = true };
            foreach (var effect in clinicalEffects)
            {
                if (effect.Key != key && !(key == "dehydration" && effect.Key == "thirst")) continue;
                icon.Detail = icon.Active ? icon.Detail + "\n" + effect.Description : effect.Description;
                icon.Active = true;
            }
            return icon;
        }
        return [
        new() { Key = "blood", Available = true,
            Active = ClinicalBleeding(s) > 0 },
        new() { Key = "sleep", Available = true, Active = s.State.SleepPressure >= .7,
            Detail = L(s.Player, "status-sleep-detail-" + sleepBand) },
        new() { Key = "defecation", Available = true, Active = s.Interactions.BowelUnits >= BowelSettlement.WarningG,
            Detail = L(s.Player, "status-bowel-detail", s.Interactions.BowelUnits, BowelSettlement.CapacityG,
                s.Interactions.BowelUnits / BowelSettlement.CapacityG * 100, BowelSettlement.ManualMinimumG,
                BowelSettlement.WarningG) },
        new() { Key = "bcomplex-deficiency", Available = bComplex.Known, Active = bComplex.Value > 0,
            Detail = bComplex.Known ? L(s.Player, "status-deficiency-detail", "B", bComplex.Value * 100) : "" },
        new() { Key = "vitamina-deficiency", Available = vitaminA.Known, Active = vitaminA.Value > 0,
            Detail = vitaminA.Known ? L(s.Player, "status-deficiency-detail", "A", vitaminA.Value * 100) : "" },
        new() { Key = "vitaminc-deficiency", Available = vitaminC.Known, Active = vitaminC.Value > 0,
            Detail = vitaminC.Known ? L(s.Player, "status-deficiency-detail", "C", vitaminC.Value * 100) : "" },
        new() { Key = "bloodtoxicity", Available = true, Active = s.Framework.Blood.Toxicity > 0 },
        new() { Key = "bug", Available = true, Active = s.Framework.Syndromes.VectorAttached,
            Detail = s.Framework.Syndromes.VectorAttached
                ? L(s.Player, "vector-hours", s.Framework.Syndromes.VectorHours, settings.Config.DiseaseExposure.VectorMaturationGameHours) : "" },
        new() { Key = "dysentery", Available = true, Active = DiseaseSyndromes.Severity(s.Framework, SymptomKit.Dysentery) > 0,
            Detail = DiseaseSyndromes.Severity(s.Framework, SymptomKit.Dysentery) > 0 ? SyndromeSource(s, s.Framework, "dysentery") : "" },
        new() { Key = "soiled", Available = true, Active = s.Framework.Dirtiness >= Sanitation.DirtyThreshold,
            Detail = L(s.Player, "medical-wash-help") + "\n" + DirtinessDetail(s) },
        new() { Key = "bait", Available = true, Active = nearbyBait },
        new() { Key = "scent", Available = true, Active = scentActive || nearbyBait,
            Detail = nearbyBait ? L(s.Player, "status-icon-help-bait") : scentActive ? L(s.Player, "status-icon-help-scent") : "" },
        new() { Key = "smoke", Available = true, Active = s.SmokeExposureSeconds >= 30,
            Detail = s.SmokeExposureSeconds >= 30 ? L(s.Player, "status-icon-help-smoke") : "" },
        new() { Key = "chemical-gas", Available = true, Active = s.ChemicalExposure > 0 || s.Environment?.ToxicGas > 0,
            Detail = s.ChemicalExposure > 0 || s.Environment?.ToxicGas > 0 ? L(s.Player, "status-icon-help-chemical-gas") : "" },
        ClinicalIcon("dehydration"), ClinicalIcon("hypothermia"), ClinicalIcon("heat-illness"),
        ClinicalIcon("ketosis"), ClinicalIcon("bone-weakness"), ClinicalIcon("anemia")
        ];
    }

    private static (bool Known, double Value) KnownBurden(Session s, string id)
    {
        var i = Array.FindIndex(Nutrients.All, n => n.Id == id);
        return i >= 0 && s.Framework.Nutrition.Known[i]
            ? (true, s.Framework.Nutrition.DeficiencyBurden[i]) : (false, 0);
    }

    private static (bool Known, double Value) MaxKnownBurden(Session s, params string[] ids)
    {
        var values = ids.Select(id => KnownBurden(s, id)).ToArray();
        return (values.Any(v => v.Known), values.Where(v => v.Known).Select(v => v.Value).DefaultIfEmpty().Max());
    }
}
