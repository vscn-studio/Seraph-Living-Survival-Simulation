using Cairo;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Client;

// The world is occluded independently of this small sleep-pressure indicator.
internal sealed class ClosedEyeRestDisplay(ICoreClientAPI api) : IDisposable
{
    private readonly BlockPos eyePos = new(0);
    private SleepTipDeck? tips;
    private string? tip;
    private const double TipSeconds = 6;
    private LoadedTexture? eye, letter, hint;
    private int eyeStep = -1;
    private string? locale;
    private double scale, lastTime, elapsed, asleep, tipAge, nextSample, lightTarget, opening;
    private bool active;
    internal double Light { get; private set; }
    internal double Asleep => asleep;
    internal const double DreamPeriod = 13;
    internal static double Openness(double pressure) => double.IsFinite(pressure) ? 1 - Math.Clamp(pressure, 0, 1) : 0;
    internal static bool Accelerating(bool sleeping, bool paused, ModSleeping? clock) =>
        sleeping && !paused && clock is { AllSleeping: true, GameSpeedBoost: >= 1 };

    internal void Advance(ServerSnapshot state, double time)
    {
        var dt = active ? Math.Clamp(time - lastTime, 0, .25) : 0;
        lastTime = time;
        elapsed += dt;
        asleep = state.IsSleeping ? asleep + dt : 0;
        tipAge += dt;
        if (!active || elapsed >= nextSample)
        {
            nextSample = elapsed + .25;
            var level = DarkAdaptationRenderer.EyeLight(api, eyePos, api.World.Player.Entity);
            lightTarget = Math.Pow(Math.Clamp(level / 31d, 0, 1), 1.55);
        }
        var target = Openness(state.SleepPressure);
        opening = active ? opening + (target - opening) * (1 - Math.Exp(-dt * 6)) : target;
        Light = active ? Light + (lightTarget - Light) * (1 - Math.Exp(-dt * 2.6)) : lightTarget;
        active = true;
    }

    internal void Draw(int width, int height, double closure,
        Action<LoadedTexture, double, double, double, double, double> draw)
    {
        if (closure < .6) return;
        var alpha = Math.Clamp((closure - .6) * 2.5, 0, 1);
        var size = Math.Min(Math.Max(Math.Clamp(RuntimeEnv.GUIScale, .75, 2.5), height / 880d),
            Math.Min(width / 290d, height / 245d));
        var x = width / 2d; var y = height / 2d;
        var step = (int)Math.Round(opening * 80);
        if (eyeStep != step)
        {
            using var surface = Eye(step / 80d);
            CairoTextureUpload.Update(api, surface, ref eye);
            eyeStep = step;
        }
        draw(eye!, x, y, 108 * size, 62 * size, alpha);
        if (letter == null)
        {
            using var glyph = Letter();
            CairoTextureUpload.Update(api, glyph, ref letter);
        }
        for (var side = -1; side <= 1; side += 2)
        for (var i = 0; i < 3; i++)
        {
            var phase = (elapsed / 3.4 + i / 3d + (side < 0 ? 0 : .16)) % 1;
            var z = (9 + 9 * phase) * size;
            draw(letter!, x + side * (40 + 24 * phase + Math.Sin(phase * 6.28) * 3) * size,
                y - (10 + 42 * phase) * size, z, z, alpha * Math.Sin(phase * Math.PI));
        }
        tips ??= new SleepTipDeck(id => api.ModLoader.IsModEnabled(id));
        if (tip == null || tipAge >= TipSeconds)
        {
            tip = tips.Next();
            tipAge = 0;
            hint?.Dispose(); hint = null;
        }
        if (hint == null || locale != Lang.CurrentLocale || scale != RuntimeEnv.GUIScale)
        {
            using var font = CairoFont.WhiteSmallText().WithFontSize(19).WithStroke([.045, .027, .018, .8], 1);
            font.Color = [.93, .85, .68, 1];
            var text = api.Gui.TextTexture.GenTextTexture(LocalizedText.Get(tip), font);
            hint?.Dispose(); hint = text;
            locale = Lang.CurrentLocale; scale = RuntimeEnv.GUIScale;
        }
        var fit = Math.Min(Math.Max(1, size / Math.Max(.65, scale)), width * .84 / Math.Max(1, hint.Width));
        var fade = Math.Clamp(Math.Min(tipAge, TipSeconds - tipAge) / .45, 0, 1);
        draw(hint, x, y + 65 * size, hint.Width * fit, hint.Height * fit, alpha * fade);
    }

    // Tapered lids and negative space around a fixed circular iris. The moving
    // lid clips the iris instead of squashing the eyeball as the aperture narrows.
    internal static ImageSurface Eye(double open)
    {
        var image = new ImageSurface(Format.Argb32, 280, 160);
        using var c = new Context(image);
        var top = 113 - open * 117;
        const double bottom = 113;
        void Almond(double upper, double lower)
        {
            c.MoveTo(8, 74);
            c.CurveTo(87, upper, 193, upper, 272, 74);
            c.CurveTo(193, lower, 87, lower, 8, 74);
            c.ClosePath();
        }
        c.SetSourceRGBA(1, .83, .51, 1);
        Almond(top - 16, bottom + 11); c.Fill();
        c.Save();
        Almond(top + 5 * open, bottom); c.Clip();
        c.SetSourceRGB(.11, .069, .047); c.Paint();
        c.SetSourceRGB(.99, .87, .65);
        c.Arc(140, 64, 42, 0, 2 * Math.PI); c.Fill();
        c.SetSourceRGB(.17, .106, .062);
        c.Arc(140, 64, 28, 0, 2 * Math.PI); c.Fill();
        c.SetSourceRGB(1, .94, .74);
        c.Arc(154, 51, 10, 0, 2 * Math.PI); c.Fill();
        c.Restore();
        for (var side = -1; side <= 1; side += 2)
        {
            c.Save(); c.Translate(140, 0); c.Scale(side, 1);
            c.MoveTo(41, 107); c.CurveTo(79, 106, 111, 94, 132, 74);
            c.CurveTo(118, 97, 86, 114, 41, 107); c.Fill();
            c.MoveTo(91, 94); c.LineTo(120, 115); c.LineTo(105, 90); c.ClosePath(); c.Fill();
            c.MoveTo(59, 103); c.LineTo(81, 131); c.LineTo(73, 100); c.ClosePath(); c.Fill();
            c.Restore();
        }
        image.Flush();
        return image;
    }

    private static ImageSurface Letter()
    {
        var image = new ImageSurface(Format.Argb32, 64, 64);
        using var c = new Context(image);
        c.SetSourceRGBA(1, .85, .56, 1);
        c.MoveTo(5, 11); c.LineTo(51, 4); c.LineTo(54, 11); c.LineTo(23, 50);
        c.LineTo(58, 42); c.LineTo(54, 55); c.LineTo(10, 60); c.LineTo(7, 53);
        c.LineTo(37, 16); c.LineTo(7, 23); c.ClosePath(); c.Fill();
        return image;
    }

    internal void Reset()
    {
        if (!active) return;
        active = false;
        lastTime = elapsed = tipAge = asleep = Light = 0;
        hint?.Dispose(); hint = null; tip = null;
    }

    public void Dispose()
    {
        Reset();
        eye?.Dispose(); letter?.Dispose();
    }
}
