using Seraph.Network;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace Seraph.Client;

/// <summary>Read-only server projection, available without the optional ImGui integration.</summary>
internal sealed class SurvivalHud(ICoreClientAPI api, Func<bool>? fresh = null, Func<int>? darkStage = null) : HudElement(api)
{
    private readonly ScentHud scentHud = new(api);
    private readonly StatusIconPublisher statusIcons = new(api);
    private BodyStatusHud? bodyHud;
    private BodyStatusHud BodyHud => bodyHud ??= new(capi);
    private readonly SlowCallbackProbe updateProbe = new("client.survival-hud.update", 50);
    private ServerSnapshot? current;
    private bool isStale;
    private string? lastLocale;
    private PressureStatus? pressure;
    private readonly ActionProgressPresentation actionView = new();
    private readonly ActionRingRenderer actionRing = new(api);
    internal void UpdatePressure(PressureStatus? status) => pressure = status;
    private static readonly string[] GaugeKeys = ["health", "hydration", "oxygen", "stamina", "fatigue", "bowel"];
    private readonly (float Value, float Maximum, string Tooltip)[] barValues = new (float, float, string)[6];
    private readonly GuiElementStatbar?[] gaugeBars = new GuiElementStatbar?[GaugeKeys.Length];
    private float adrenalineBonus;
    private LoadedTexture? adrenalineFill;
    private (double Width, double Height, int Start, int End, int Lines) lastFill;

    public override bool Focusable => false;
    public override double InputOrder => 1;
    public override bool ShouldReceiveKeyboardEvents() => false;

    // This HUD is informational. GuiDialog normally consumes the whole composer
    // rectangle, including the hotbar beneath it. Forward motion to hover controls
    // but never claim pointer input intended for the inventory.
    public override void OnMouseDown(MouseEvent args) { }
    public override void OnMouseUp(MouseEvent args) { }
    public override void OnMouseMove(MouseEvent args)
    {
        var handled = args.Handled;
        base.OnMouseMove(args);
        args.Handled = handled;
    }

    public void ToggleVisibility() => BodyHud.ToggleVisibility();

    public void Update(ServerSnapshot? snapshot, bool stale)
    {
        using var timing = updateProbe?.Measure(capi);
        if (snapshot != null && ReferenceEquals(current, snapshot) && isStale == stale
            && lastLocale == Lang.CurrentLocale && IsOpened()) return;
        lastLocale = Lang.CurrentLocale;
        current = snapshot; isStale = stale;
        statusIcons.Update(stale ? null : snapshot, darkStage?.Invoke() ?? 0);
        BodyHud.Update(snapshot, stale);
        if (snapshot is null) { NativeHudReplacement.Active = false; actionView.Reset(); actionRing.ClearText(); TryClose(); return; }
        if (SingleComposer is null)
        {
            var bars = capi.Gui.CreateCompo("vsslssmod-life-bars",
                ElementBounds.Fixed(EnumDialogArea.CenterBottom, 0, 0, 850, 140).WithFixedAlignmentOffset(0, 5));
            double[][] colors = [GuiStyle.HealthBarColor, [0.15, 0.6, 0.95], GuiStyle.OxygenBarColor,
                [0.2, 0.85, 0.35], [0.8, 0.6, 0.2], [0.6, 0.4, 0.2]];
            for (var i = 0; i < 6; i++)
            {
                var barBounds = ElementStdBounds.Statbar(i % 2 == 0 ? EnumDialogArea.LeftTop : EnumDialogArea.RightTop, 850 * 0.41)
                    .WithFixedHeight(10).WithFixedAlignmentOffset(i % 2 == 0 ? 0 : -1, 45 - i / 2 * 20);
                if (i % 2 == 0) bars.AddStatbar(barBounds, colors[i], "bar" + i);
                else bars.AddInvStatbar(barBounds, colors[i], "bar" + i);
            }
            SingleComposer = bars.Compose();
            for (var i = 0; i < GaugeKeys.Length; i++)
            {
                var n = i;
                var bar = bars.GetStatbar("bar" + i);
                gaugeBars[i] = bar;
                bar.ShowValueOnHover = false;
                MetricTrendDisplay.For(capi)?.Bind(bar, "hud-" + GaugeKeys[i]);
                bar.onGetStatbarValue = () => barValues[n].Tooltip ?? "";
                bar.SetLineInterval(GaugeKeys[i] switch { "health" => 1, "oxygen" => 1000, "bowel" => 1000, "hydration" => 1000, _ => 0.1f });
            }
        }
        var healthValid = false;
        var oxygenValid = false;
        for (var i = 0; i < GaugeKeys.Length; i++)
        {
            var key = GaugeKeys[i];
            HudGauge? g = null;
            foreach (var gauge in snapshot.Gauges)
                if (gauge.Key == key) { g = gauge; break; }
            var valid = !stale && g is { Available: true } && double.IsFinite(g.Value) && double.IsFinite(g.Maximum)
                && g.Maximum > 0 && g.Maximum <= float.MaxValue;
            if (key == "health") healthValid = valid;
            if (key == "oxygen") oxygenValid = valid;
            var value = valid ? (float)Math.Clamp(g!.Value, 0, g.Maximum) : 0;
            var maximum = valid ? (float)g!.Maximum : 1;
            if (key == "stamina") adrenalineBonus = valid && double.IsFinite(g!.HighlightValue) ? (float)Math.Clamp(g!.HighlightValue, 0, value) : 0;
            var tooltip = LocalizedText.Get("vsslssmod:hud-gauge-" + key);
            if (valid)
                tooltip += key switch
                {
                    "stamina" or "fatigue" => $" {value * 100:0}/{maximum * 100:0}%",
                    "hydration" => $" {value:0}/{maximum:0} g",
                    "bowel" => $" {value / 1000:0.00}/{maximum / 1000:0.00} kg",
                    _ => $" {value:0.0}/{maximum:0.0}"
                };
            var next = (value, maximum, tooltip);
            var previous = barValues[i];
            if (previous == next) continue;
            barValues[i] = next;
            var bar = gaugeBars[i]!;
            // Native SetValues builds the hover texture synchronously when enabled.
            // Leave hidden text dirty until the pointer first reaches this bar.
            if (previous.Tooltip != tooltip) bar.ShowValueOnHover = false;
            if (previous.Maximum != maximum || FillChanged(bar.Bounds.InnerWidth, bar.GetValue(), value, maximum))
            {
                bar.ShowValueOnHover = bar.Bounds.PointInside(capi.Input.MouseX, capi.Input.MouseY);
                bar.SetValues(value, 0, maximum);
            }
        }
        if (!IsOpened()) TryOpen();
        NativeHudReplacement.Active = NativeHudReplacement.Available && IsOpened() && healthValid && oxygenValid;
        SingleComposer.Enabled = NativeHudReplacement.Active;
    }

    internal static bool FillChanged(double width, float previous, float value, float maximum)
        => width <= 0 || (previous / (double)maximum > .01) != (value / (double)maximum > .01)
            || Math.Round(width * previous / maximum) != Math.Round(width * value / maximum);

    private void RefreshHoveredGauge()
    {
        var x = capi.Input.MouseX;
        var y = capi.Input.MouseY;
        for (var i = 0; i < gaugeBars.Length; i++)
        {
            var bar = gaugeBars[i];
            if (bar is null || bar.ShowValueOnHover || !bar.Bounds.PointInside(x, y)) continue;
            var gauge = barValues[i];
            bar.ShowValueOnHover = true;
            bar.SetValues(gauge.Value, 0, gauge.Maximum);
        }
    }

    public override void OnRenderGUI(float deltaTime)
    {
        var valid = !isStale && (fresh?.Invoke() ?? true);
        statusIcons.Update(valid ? current : null, darkStage?.Invoke() ?? 0);
        if (SingleComposer is { Enabled: true }) RefreshHoveredGauge();
        base.OnRenderGUI(deltaTime);
        if (valid && adrenalineBonus > 0 && SingleComposer is { Enabled: true }
            && SingleComposer.GetElement("bar3") is GuiElementStatbar staminaBar)
            RenderStaminaBonus(staminaBar);
        scentHud.Render(valid ? current : null);
        actionView.Update(current, pressure, deltaTime, capi.World.Player?.Entity.Alive == true && valid, capi.IsGamePaused);
        if (!actionView.Visible) { actionRing.ClearText(); return; }
        var key = actionView.Action switch {
            "drink" or "defecate" or "clean" or "clean-body" or "clean-wound" or "bathe" or "bathe-wound" or "well-bucket-raise" or "pressure" => actionView.Action,
            _ => "generic"
        };
        var label = LocalizedText.Get("vsslssmod:world-action-" + key);
        if (actionView.Activity && pressure is { } p)
            label += "\n" + Lang.Get("vsslssmod:pressure-duration", actionView.Seconds.ToString("0.0"))
                + "\n" + Lang.Get("vsslssmod:pressure-flow", p.BeforeMlPerMinute.ToString("0.0"), p.EffectiveMlPerMinute.ToString("0.0"));
        actionRing.Render(actionView, label);
    }

    // AddInvStatbar fills from the right. Only the new part of the filled bar
    // is yellow. Rounding both edges independently keeps the join stable at 100%.
    internal static (int Start, int End) BonusSpan(double width, double value, double bonus, double maximum)
    {
        if (!(width > 0 && maximum > 0 && bonus > 0 && value > 0)
            || !double.IsFinite(width + value + bonus + maximum)) return default;
        value = Math.Min(value, maximum);
        int Edge(double v) => (int)Math.Round(width * (1 - v / maximum));
        return (Edge(value), Edge(Math.Max(0, value - bonus)));
    }

    private void RenderStaminaBonus(GuiElementStatbar bar)
    {
        var b = bar.Bounds;
        var maximum = barValues[3].Maximum;
        var (start, end) = BonusSpan(b.InnerWidth, bar.GetValue(), adrenalineBonus, maximum);
        if (end <= start || b.InnerHeight < 1) return;
        var lines = Math.Min(50, (int)(maximum / .1f));
        var key = (b.InnerWidth, b.InnerHeight, start, end, lines);
        var width = b.OuterWidthInt + 1;
        var height = (int)b.OuterHeight + 1;
        if (adrenalineFill is not { Disposed: false } || key != lastFill)
        {
            using var surface = new ImageSurface(Format.Argb32, width, height);
            using var context = new Context(surface);
            DrawBonus(context, bar, b.InnerWidth, b.InnerHeight, start, end, lines);
            CairoTextureUpload.Update(capi, surface, ref adrenalineFill);
            lastFill = key;
        }
        capi.Render.RenderTexture(adrenalineFill!.TextureId, b.renderX, b.renderY, width, height, 51);
    }

    internal static void DrawBonus(Context ctx, GuiElementStatbar bar, double width, double height,
        int start, int end, int lines)
    {
        ctx.Save();
        ctx.Rectangle(start, 0, end - start, height);
        ctx.Clip();
        // Clip the whole fill instead of framing the join between yellow and green.
        GuiElement.RoundRectangle(ctx, start, 0, width - start, height, 1);
        ctx.ClipPreserve();
        ctx.SetSourceRGB(1, .82, .12);
        ctx.FillPreserve();
        ctx.LineWidth = GuiElement.scaled(2);
        ctx.SetSourceRGB(.4, .33, .05);
        ctx.Stroke();
        bar.EmbossRoundRectangleElement(ctx, start, 0, width - start, height, false, 2, 1);
        ctx.LineWidth = GuiElement.scaled(2.2);
        ctx.SetSourceRGBA(0, 0, 0, .5);
        for (var i = 1; i < lines; i++)
        {
            var x = width * i / lines;
            ctx.MoveTo(x, 0);
            ctx.LineTo(x, Math.Max(3, height - 1));
        }
        ctx.Stroke();
        ctx.Restore();
    }

    public override void OnGuiClosed()
    {
        statusIcons.Update(null, 0);
        base.OnGuiClosed();
    }

    public override void Dispose() { statusIcons.Update(null, 0); adrenalineFill?.Dispose(); adrenalineFill = null; bodyHud?.Dispose(); scentHud.Dispose(); actionRing.Dispose(); base.Dispose(); }
}
