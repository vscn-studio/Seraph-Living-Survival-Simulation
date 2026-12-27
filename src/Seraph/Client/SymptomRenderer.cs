using HarmonyLib;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.GameContent;

namespace Seraph.Client;

/// <summary>Symptoms and a single closed-eye yaw change; never writes controls, movement vectors or server physiology.</summary>
internal sealed class SymptomRenderer : IDisposable
{
    private readonly ICoreClientAPI api;
    private readonly Func<ServerSnapshot?> snapshot;
    private double elapsed;
    private readonly EyeClosureCycle eyes = new();
    private readonly Harmony harmony = new("vsslssmod.symptomvisuals");
    private readonly SymptomPostProcess postProcess;
    private readonly ClosedEyeOrientation orientation;
    private static SymptomRenderer? active;
    private double fatigue, blur, reliefUntil;
    private LoadVisuals loadVisuals;
    private double closedEyeClosure, closedEyePhase;
    private ModSleeping? sleepClock;
    private bool sleepView, composedForGui;
    private ServerSnapshot? lastVisualSnapshot;
    private long lastTurnSequence = -1;
    private double steadyLook, lastYaw, lastPitch;
    private bool hasLook;
    private bool Valid => !failed
        && api.World.Player?.Entity.Alive == true && snapshot() is { } state
        && (state.SymptomVisuals || state.IsSleeping || state.IsClosedEyeResting || closedEyeClosure > 0);
    private static bool RenderNativeLids() => active is not { } owner || owner.failed
        || owner.api.World.Player?.Entity.Alive != true || owner.snapshot() is null;
    private static bool RenderGuis() => active is not { } owner || !owner.Valid || owner.sleepView
        || owner.VisibleClosure <= .01 || SymptomRegions.HasMenu(owner.api);

    // During acceleration, compose before the native GUI so chat uses its normal
    // rendering, input focus and transparency. F4 skips Ortho and falls back to the final pass.
    private static bool BeforeGui()
    {
        if (active is { sleepView: true, Valid: true } owner)
        {
            owner.RenderFinalFrame();
            owner.composedForGui = owner.sleepView;
        }
        return RenderGuis();
    }

    private static IEnumerable<CodeInstruction> FilterDialogs(IEnumerable<CodeInstruction> instructions)
    {
        // VS Director replaces ShouldReceiveRenderEvents. Leave its visibility decision
        // intact in either patch order and filter only the subsequent draw call.
        var draw = AccessTools.Method(typeof(GuiDialog), nameof(GuiDialog.OnRenderGUI), [typeof(float)]);
        var filtered = AccessTools.Method(typeof(SymptomRenderer), nameof(RenderDialog));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(draw))
            {
                instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                instruction.operand = filtered;
            }
            yield return instruction;
        }
    }

    internal static bool VisibleDuringSleep(GuiDialog dialog) =>
        dialog.GetType().FullName == "Vintagestory.Client.NoObf.HudDialogChat" || SymptomRegions.IsProtected(dialog);
    private static void RenderDialog(GuiDialog dialog, float deltaTime)
    {
        if (active?.composedForGui != true || VisibleDuringSleep(dialog)) dialog.OnRenderGUI(deltaTime);
    }
    private double VisibleClosure => Math.Max(eyes.Closure, closedEyeClosure);
    private double VisibleBlur => blur;
    private static void AfterPerception(float dt) => active?.Advance(dt);
    private static void AfterWindowRender()
    {
        if (active is not { } owner) return;
        if (!owner.composedForGui) owner.RenderFinalFrame();
        owner.composedForGui = false;
    }
    internal bool RequestDreamSample(ServerSnapshot state) => !failed && postProcess.RequestDreamSample(state);
    internal void Reset() { eyes.Reset(); loadVisuals = default; fatigue = blur = elapsed = reliefUntil = closedEyeClosure = closedEyePhase = steadyLook = 0; lastTurnSequence = -1; hasLook = sleepView = composedForGui = false; lastVisualSnapshot = null; postProcess.ClearRest(); }
    private void Advance(float dt)
    {
        if (!Valid) { Reset(); return; }
        var state = snapshot()!;
        if (lastVisualSnapshot is { } old && (old.SessionEpoch != state.SessionEpoch || old.LifeGeneration != state.LifeGeneration)) Reset();
        // Menus/F4 do not change symptom ownership. A true pause freezes presentation time.
        var step = api.IsGamePaused ? 0 : dt;
        elapsed += float.IsFinite(step) ? Math.Clamp(step, 0, .25f) : 0;
        if (!ReferenceEquals(state, lastVisualSnapshot))
        {
            var speed = Math.Max(.001, api.World.Calendar.SpeedOfTime * 24d / Math.Max(1, api.World.Calendar.HoursPerDay));
            reliefUntil = elapsed + Math.Max(0, state.AlertnessReliefSeconds) / speed;
            if (state.SleepEyes is { } cycle)
            {
                eyes.Restore(new(cycle.OpenTime, cycle.Phase, cycle.Hold, cycle.Closing, cycle.Sequence));
                TurnAtClosure(state);
            }
            lastVisualSnapshot = state;
        }
        var relief = elapsed < reliefUntil;
        var sleeping = state.IsSleeping;
        var closedEyeResting = sleeping || state.IsClosedEyeResting;
        var pressure = double.IsFinite(state.SleepPressure) ? Math.Clamp(state.SleepPressure - state.TeaPressureOffset, 0, 1) : 0;
        eyes.Advance(step, state.SymptomVisuals && !closedEyeResting && !relief && pressure >= .9
            ? pressure : 0);
        // Waiting for teammates, exhausted allowance and K rest keep a normal view.
        if (sleeping) sleepClock ??= api.ModLoader?.GetModSystem<ModSleeping>();
        sleepView = ClosedEyeRestDisplay.Accelerating(sleeping, api.IsGamePaused, sleepClock);
        if (!sleepView)
        {
            if (closedEyePhase > 0) postProcess.ClearRest();
            closedEyePhase = closedEyeClosure = 0;
        }
        else if (float.IsFinite(step) && step > 0)
        {
            closedEyePhase = Math.Min(1, closedEyePhase + Math.Min(step, .25f) / .7);
            closedEyeClosure = closedEyePhase * closedEyePhase * (3 - 2 * closedEyePhase);
        }
        TurnAtClosure(state);
        if (float.IsFinite(step) && step > 0)
        {
            var yaw = api.Input.MouseYaw; var pitch = api.Input.MousePitch;
            if (float.IsFinite(yaw) && float.IsFinite(pitch))
            {
                var stable = hasLook && Math.Abs(Math.IEEERemainder(yaw - lastYaw, Math.PI * 2)) + Math.Abs(pitch - lastPitch) < .04 * Math.Min(step, .25f);
                steadyLook = stable ? Math.Min(3, steadyLook + Math.Min(step, .25f)) : 0;
                lastYaw = yaw; lastPitch = pitch; hasLook = true;
            }
            else { steadyLook = 0; hasLook = false; }
        }
        var gauge = state.Gauges.FirstOrDefault(g => g.Key == "fatigue" && g.Available);
        var fatigueValue = state.SymptomVisuals ? gauge?.Value ?? 0 : 0;
        var target = LoadVisuals.Evaluate(fatigueValue, !state.SymptomVisuals || closedEyeResting || relief ? 0 : pressure);
        loadVisuals = loadVisuals.Approach(target, step);
        // Relief and actual sleep clear this presentation immediately; persisted severity is never an input.
        if (relief || closedEyeResting) loadVisuals = loadVisuals with { Blur = 0, Center = 0, Lid = 0, Ghost = 0 };
        fatigue = loadVisuals.Edge;
        blur = loadVisuals.Blur;
    }

    private void TurnAtClosure(ServerSnapshot state)
    {
        if (!eyes.JustClosed || eyes.Sequence == lastTurnSequence) return;
        lastTurnSequence = eyes.Sequence;
        orientation.TryTurn(state);
    }

    private static double Severity(ServerSnapshot state, string id) => !state.SymptomVisuals ? 0 : state.ClinicalEffects
        .Where(e => e.Key == id && double.IsFinite(e.Severity))
        .Select(e => Math.Clamp(e.Severity, 0, 1)).DefaultIfEmpty().Max();
    private bool failed;
    internal SymptomRenderer(ICoreClientAPI api, Func<ServerSnapshot?> snapshot)
    {
        this.api = api; this.snapshot = snapshot; postProcess = new(api, snapshot); orientation = new(api); active = this;
        // Vanilla otherwise paints a second, slower fade and an exit prompt over the wake transition.
        harmony.Patch(AccessTools.Method(typeof(Vintagestory.GameContent.EyesOverlayRenderer), "OnRenderFrame"),
            prefix: new HarmonyMethod(typeof(SymptomRenderer), nameof(RenderNativeLids)));
        var guiType = AccessTools.TypeByName("Vintagestory.Client.NoObf.GuiManager");
        var guiMethod = guiType is null ? null : AccessTools.DeclaredMethod(guiType, "OnRenderFrameGUI", [typeof(float)]);
        if (guiMethod is not null) harmony.Patch(guiMethod,
            prefix: new HarmonyMethod(typeof(SymptomRenderer), nameof(BeforeGui)),
            transpiler: new HarmonyMethod(typeof(SymptomRenderer), nameof(FilterDialogs)));
        else api.Logger.Warning("[vsslssmod] Eye closure HUD suppression unavailable on this game build.");
        harmony.Patch(AccessTools.Method(typeof(PerceptionEffects), nameof(PerceptionEffects.OnBeforeGameRender)),
            postfix: new HarmonyMethod(typeof(SymptomRenderer), nameof(AfterPerception)));
        // 1.22.7 invokes this after GUI and Done even when F4 skips Ortho entirely.
        var clientType = AccessTools.TypeByName("Vintagestory.Client.NoObf.ClientMain");
        var finalMethod = clientType is null ? null : AccessTools.DeclaredMethod(clientType, "RenderToDefaultFramebuffer", [typeof(float)]);
        if (finalMethod is not null)
            harmony.Patch(finalMethod, postfix: new HarmonyMethod(typeof(SymptomRenderer), nameof(AfterWindowRender)));
        else api.Logger.Warning("[vsslssmod] Final symptom composition unavailable on this game build.");
    }

    private void RenderFinalFrame()
    {
        if (!Valid || snapshot() is not { } state) { Reset(); return; }
        var resting = state.IsSleeping || state.IsClosedEyeResting;
        try
        {
            var dehydration = Severity(state, "dehydration"); var blood = Severity(state, "blood-loss");
            var heat = Severity(state, "heat-illness");
            // Vitamin A burden limits world-only dark adaptation before GUI composition.
            var intensity = Math.Max(Math.Max(dehydration, blood), heat);
            var dozing = !resting && eyes.Warning ? 1 : 0;
            var closure = VisibleClosure;
            var visibleBlur = VisibleBlur;
            if (closure > 0 || fatigue > 0 || visibleBlur > 0 || loadVisuals.Lid > 0 || intensity > 0 || dozing > 0 || sleepView)
                postProcess.Render(elapsed, visibleBlur, fatigue, closure, intensity,
                    heat > 0 ? .5 : 0, 0, 0, 0, sleepView ? [] : SymptomRegions.Menus(api), dozing,
                    sleepView ? state : null, loadVisuals.Center, loadVisuals.Lid,
                    loadVisuals.Ghost * Math.Clamp((steadyLook - .4) / 1.2, 0, 1));
        }
        catch (Exception ex)
        {
            failed = true; Reset();
            api.Logger.Warning("[vsslssmod] Symptom overlay disabled: {0}", ex.Message);
        }
    }
    public void Dispose()
    {
        Reset(); if (ReferenceEquals(active, this)) active = null;
        harmony.UnpatchAll("vsslssmod.symptomvisuals");
        postProcess.Dispose();
    }
}
