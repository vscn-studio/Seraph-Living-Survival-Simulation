using Seraph.Core.Framework;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Seraph.Client;

internal sealed class ScentDebugRenderer : IRenderer
{
    private readonly ICoreClientAPI api;
    private readonly Dictionary<long, (string Text, GuiComposer Panel)> labels = [];
    private readonly List<(ScentMarker Marker, Box Body)> visible = new(12);
    private readonly List<Box> occupied = new(26);
    private double lastScale;
    private readonly double[] matrix = new double[16];
    private ScentDebugFrame? frame;
    private long received;
    private int hovered = -1;
    public double RenderOrder => .96;
    public int RenderRange => 128;

    internal ScentDebugRenderer(ICoreClientAPI api)
    {
        this.api = api;
        api.Event.RegisterRenderer(this, EnumRenderStage.Ortho, "vsslssmod-scent-labels");
    }

    internal void Update(ScentDebugFrame next)
    {
        if (next.Markers.Length > 77 || next.Markers.Length == 0 && next.Status.Length == 0) { Clear(); return; }
        foreach (var id in labels.Keys.Where(id => id > 0 && !next.Markers.Any(m => m.AnimalId == id)).ToArray())
        {
            labels[id].Panel.Dispose();
            labels.Remove(id);
        }
        frame = next;
        received = api.World.ElapsedMilliseconds;
        hovered = -1;
    }

    public void OnRenderFrame(float dt, EnumRenderStage stage)
    {
        if (frame == null) return;
        if (api.World.Player?.Entity is not { } viewer || viewer.Pos.Dimension != frame.Dimension
            || api.World.ElapsedMilliseconds - received > 3500) { Clear(); return; }
        var render = api.Render;
        Mat4d.Mul(matrix, render.PerspectiveProjectionMat, render.PerspectiveViewMat);
        var previous = render.CurrentActiveShader;
        var gui = render.GetEngineShader(EnumShaderProgram.Gui);
        if (previous != gui) { previous?.Stop(); gui.Use(); }
        try { DrawLabels(frame, dt); }
        finally { if (previous != gui) { gui.Stop(); previous?.Use(); } }
    }

    internal readonly record struct Clip(double X, double Y, double W);
    private Clip Project(double x, double y, double z)
    {
        double Row(int k) => x * matrix[k] + y * matrix[k + 4] + z * matrix[k + 8] + matrix[k + 12];
        return new(Row(0), Row(1), Row(3));
    }

    // A carrier's feet are usually outside or behind the near plane. Clip
    // both ends in homogeneous space before dividing by W for the HUD.
    internal static bool ClipSegment(ref Clip a, ref Clip b)
    {
        static bool Plane(ref Clip a, ref Clip b, double u, double v)
        {
            if (u < 0 && v < 0) return false;
            if (u < 0 || v < 0)
            {
                var t = u / (u - v);
                var hit = new Clip(a.X + (b.X-a.X)*t, a.Y + (b.Y-a.Y)*t, a.W + (b.W-a.W)*t);
                if (u < 0) a = hit; else b = hit;
            }
            return true;
        }
        return Plane(ref a, ref b, a.W - .05, b.W - .05)
            && Plane(ref a, ref b, a.W + a.X, b.W + b.X) && Plane(ref a, ref b, a.W - a.X, b.W - b.X)
            && Plane(ref a, ref b, a.W + a.Y, b.W + b.Y) && Plane(ref a, ref b, a.W - a.Y, b.W - b.Y);
    }

    private float X(Clip p) => (float)((1 + p.X / p.W) * api.Render.FrameWidth * .5);
    private float Y(Clip p) => (float)((1 - p.Y / p.W) * api.Render.FrameHeight * .5);
    private static bool Visible(Clip p) => p.W >= .05 && Math.Abs(p.X) <= p.W && Math.Abs(p.Y) <= p.W;

    private double Stroke(Clip a, Clip b, int color, float width, float mx, float my)
    {
        if (!ClipSegment(ref a, ref b)) return double.PositiveInfinity;
        var x = X(a); var y = Y(a); var u = X(b); var v = Y(b);
        var dx = u - x; var dy = v - y;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length >= .5f)
        {
            var r = api.Render;
            r.GlPushMatrix();
            try
            {
                r.GlTranslate(x, y, 0);
                r.GlRotate(MathF.Atan2(dy, dx) * (180f / MathF.PI), 0, 0, 1);
                r.RenderRectangle(0, -width / 2, 55, length + .5f, width, color);
            }
            finally { r.GlPopMatrix(); }
        }
        return SegmentDistanceSquared(mx, my, x, y, u, v);
    }

    private void DrawLabels(ScentDebugFrame data, float dt)
    {
        var render = api.Render;
        var points = data.Markers;
        var mx = api.Input.MouseGrabbed ? render.FrameWidth / 2 : api.Input.MouseX;
        var my = api.Input.MouseGrabbed ? render.FrameHeight / 2 : api.Input.MouseY;
        var scale = (float)RuntimeEnv.GUIScale;
        var best = Math.Pow(18 * scale, 2);
        hovered = -1;
        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (p.AnimalId != 0) continue;
            var x = p.X; var y = p.Y; var z = p.Z;
            if (p.Self && api.World.Player.Entity is { } self)
            {
                x = self.Pos.X; y = self.Pos.InternalY + .38; z = self.Pos.Z;
            }
            if (p.Previous > 0 && p.Previous <= i)
            {
                var a = points[p.Previous - 1];
                var dx = x - a.X; var dy = y - a.Y; var dz = z - a.Z;
                if (dx * dx + dy * dy + dz * dz <= 4096)
                {
                    var start = Project(a.X, a.Y, a.Z);
                    for (var j = 1; j <= 6; j++)
                    {
                        var t = j / 6d;
                        var arc = 4 * t * (1 - t);
                        var end = Project(a.X + dx*t + p.WindX*arc, a.Y + dy*t + .45*arc, a.Z + dz*t + p.WindZ*arc);
                        var d = Stroke(start, end, a.Color, 3 * scale, mx, my);
                        if (d < best) { hovered = i; best = d; }
                        start = end;
                    }
                }
            }
            var point = Project(x, y, z);
            if (!Visible(point)) continue;
            var sx = X(point); var sy = Y(point);
            var size = 5 * scale;
            render.RenderRectangle(sx - size - 1, sy - size - 1, 56, size*2 + 2, size*2 + 2, ColorUtil.ToRgba(230, 30, 22, 16));
            render.RenderRectangle(sx - size, sy - size, 57, size*2, size*2, p.Color);
            var distance = (sx - mx) * (sx - mx) + (sy - my) * (sy - my);
            if (distance <= best) { hovered = i; best = distance; }
        }
        if (hovered >= 0 && points[hovered] is { Range: > 0 } focus)
        {
            Clip last = default;
            for (var j = 0; j <= 64; j++)
            {
                var dx = Math.Cos(j * Math.Tau / 64); var dz = Math.Sin(j * Math.Tau / 64);
                var radius = focus.Range * ScentModel.WindMultiplier(dx, dz, focus.WindX, focus.WindZ);
                var next = Project(focus.X + radius*dx, focus.Y, focus.Z + radius*dz);
                if (j > 0) Stroke(last, next, focus.Color, 1.8f * scale, mx, my);
                last = next;
            }
        }
        DrawPanels(data, mx, dt);
    }

    internal readonly record struct Box(double Left, double Top, double Right, double Bottom)
    {
        internal double Mid => (Left + Right) / 2;
        internal bool Overlaps(Box b) => Left < b.Right && Right > b.Left && Top < b.Bottom && Bottom > b.Top;
    }

    internal static bool PlaceAbove(Box body, double w, double h, double screen, double gap, List<Box> blocked, out Box label)
    {
        label = default;
        if (screen < w + 2 * gap) return false;
        // Prefer the centre. When neighbours overlap, keep the animal's head
        // inside the horizontal span of its own panel and try the next free row.
        var centre = Math.Clamp(body.Mid - w/2, gap, screen - w - gap);
        var bottom = body.Top - gap;
        while (bottom - h >= gap)
        {
            var next = double.NegativeInfinity;
            var left = centre;
            var right = centre;
            foreach (var other in blocked)
            {
                if (other.Bottom <= bottom - h || other.Top >= bottom) continue;
                if (other.Right <= centre || other.Left >= centre + w) continue;
                left = Math.Min(left, other.Left - gap - w);
                right = Math.Max(right, other.Right + gap);
                next = Math.Max(next, other.Top - gap);
            }
            if (double.IsNegativeInfinity(next))
            {
                label = new(centre, bottom - h, centre + w, bottom);
                return true;
            }
            foreach (var x in (ReadOnlySpan<double>)[left, right])
            {
                if (x < gap || x + w > screen - gap || body.Mid < x + gap || body.Mid > x + w - gap) continue;
                var candidate = new Box(x, bottom - h, x + w, bottom);
                var clear = true;
                foreach (var other in blocked)
                    if (candidate.Overlaps(other)) { clear = false; break; }
                if (clear) { label = candidate; return true; }
            }
            bottom = next;
        }
        return false;
    }

    private void DrawPanels(ScentDebugFrame data, int mx, float dt)
    {
        var screen = api.Render.FrameWidth;
        var height = api.Render.FrameHeight;
        var scale = Math.Max(.1, RuntimeEnv.GUIScale);
        if (lastScale != scale)
        {
            foreach (var value in labels.Values) value.Panel.Dispose();
            labels.Clear(); lastScale = scale;
        }
        occupied.Clear(); visible.Clear();
        var gap = Math.Ceiling(6 * scale);
        foreach (var p in data.Markers)
        {
            if (p.AnimalId == 0 || api.World.GetEntityById(p.AnimalId) is not { Alive: true, SelectionBox: { } box } a) continue;
            // Reserve the whole projected box, even when looking steeply down at a herd.
            double left = screen, right = 0, top = height, bottom = 0;
            var clipped = false;
            for (int i = 0; i < 8; i++)
            {
                var pt = Project(a.Pos.X + ((i & 1) == 0 ? box.X1 : box.X2),
                    a.Pos.InternalY + ((i & 2) == 0 ? box.Y1 : box.Y2),
                    a.Pos.Z + ((i & 4) == 0 ? box.Z1 : box.Z2));
                if (pt.W <= .05) { clipped = true; break; }
                left = Math.Min(left, X(pt)); right = Math.Max(right, X(pt));
                top = Math.Min(top, Y(pt)); bottom = Math.Max(bottom, Y(pt));
            }
            if (clipped || right <= 0 || bottom <= 0 || left >= screen || top >= height) continue;
            var body = new Box(left-gap, top-gap, right+gap, bottom+gap);
            occupied.Add(body);
            visible.Add((p, body));
        }
        // Reserve the available overhead space for wildlife first. Only scent
        // sources need pointer inspection. No animal detail is docked to the HUD.
        foreach (var (marker, body) in visible)
        {
            var panel = Panel(marker.AnimalId, marker.Detail, true);
            if (PlaceAbove(body, panel.Bounds.OuterWidth, panel.Bounds.OuterHeight, screen, gap, occupied, out var tag))
                Paint(panel, tag, dt);
        }
        if (hovered >= 0) Dock(Panel(0, data.Markers[hovered].Detail, true), mx >= screen / 2d, height * .22, dt);
        if (data.Status.Length > 0) Dock(Panel(-1, data.Status, false), true, gap, dt);
    }

    private void Dock(GuiComposer panel, bool left, double preferredY, float dt)
    {
        var w = panel.Bounds.OuterWidth; var h = panel.Bounds.OuterHeight;
        var maxY = api.Render.FrameHeight - h - 6;
        if (maxY < 6 || api.Render.FrameWidth < w + 12) return;
        for (int side = 0; side < 2; side++)
        {
            var x = left == (side == 0) ? 6 : api.Render.FrameWidth - w - 6;
            // If a group covers the preferred position, also try free space above it.
            for (var pass = 0; pass < 2; pass++)
            for (double y = pass == 0 ? Math.Clamp(preferredY, 6, maxY) : 6; y <= maxY; )
            {
                var rect = new Box(x, y, x+w, y+h);
                var next = y;
                foreach (var other in occupied)
                    if (rect.Overlaps(other)) next = Math.Max(next, other.Bottom + 4);
                if (next == y) { Paint(panel, rect, dt); return; }
                y = next;
            }
        }
    }

    private void Paint(GuiComposer panel, Box rect, float dt)
    {
        panel.Bounds.absFixedX = Math.Round(rect.Left);
        panel.Bounds.absFixedY = Math.Round(rect.Top);
        panel.Render(dt);
        occupied.Add(rect);
    }

    internal static double SegmentDistanceSquared(double x, double y, double ax, double ay, double bx, double by)
    {
        var dx = bx - ax; var dy = by - ay;
        var t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / Math.Max(1e-9, dx * dx + dy * dy), 0, 1);
        var u = ax + t * dx - x; var v = ay + t * dy - y;
        return u * u + v * v;
    }

    private GuiComposer Panel(long id, string text, bool detailed)
    {
        if (labels.TryGetValue(id, out var cached))
        {
            if (cached.Text == text) return cached.Panel;
            cached.Panel.Dispose();
            labels.Remove(id);
        }
        var panel = ComposePanel(api, id, text, detailed);
        labels[id] = (text, panel);
        return panel;
    }

    internal static GuiComposer ComposePanel(ICoreClientAPI api, long id, string text, bool detailed)
    {
        // HudTutorial uses the stock shaded overlay and half the dialog padding.
        var scale = Math.Max(.1, RuntimeEnv.GUIScale);
        var pad = GuiStyle.ElementToDialogPadding / 2;
        var overhead = id > 0;
        var font = CairoFont.WhiteSmallText().WithFontSize(overhead ? 14 : detailed ? 15 : 14);
        var lines = text.Split('\n');
        var width = Math.Ceiling(lines.Max(line => font.GetTextExtents(line).XAdvance) / scale) + 6;
        var lineHeight = Math.Ceiling(font.GetFontExtents().Height * font.LineHeightMultiplier / scale) + (overhead ? 1 : 3);
        var height = lineHeight * lines.Length;
        var vertical = detailed && !overhead ? pad : pad * .5;
        var w = width + pad * 2; var h = height + vertical * 2;
        var panel = api.Gui.CreateCompo("vsslssmod-scent-" + id, ElementBounds.Fixed(0, 0, w, h));
        panel.zDepth = 62;
        panel.AddGameOverlay(ElementBounds.Fixed(0, 0, w, h), GuiStyle.DialogLightBgColor);
        for (int i = 0; i < lines.Length; i++)
            panel.AddStaticText(lines[i], i == 0 ? font : font.Clone(),
                ElementBounds.Fixed(pad, vertical + i * lineHeight, width, lineHeight));
        return panel.Compose();
    }

    internal void Clear()
    {
        frame = null;
        foreach (var value in labels.Values) value.Panel.Dispose();
        labels.Clear();
    }

    public void Dispose()
    {
        api.Event.UnregisterRenderer(this, EnumRenderStage.Ortho);
        Clear();
    }
}
