using Seraph.Core.Framework;
using Seraph.Network;
using Vintagestory.API.Common;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Seraph.Client;

internal sealed class ScentDebugRenderer : IRenderer
{
    private const int MaximumDebugMarkers = 192;
    private const int MaximumVisionCones = 5;
    private const int VisionConeSegments = 18;
    private const int MaximumVisionLinks = 8;
    private readonly ICoreClientAPI api;
    private readonly List<ConeGeometry> coneGeometry = new(MaximumVisionCones);
    private readonly MeshData coneBatchData = new(MaximumVisionCones * VisionConeSegments * 3,
        MaximumVisionCones * VisionConeSegments * 3, withNormals: false, withUv: false, withRgba: true, withFlags: false);
    private readonly MeshData visionLinkBatchData = new(MaximumVisionLinks * 2, MaximumVisionLinks * 2,
        withNormals: false, withUv: false, withRgba: true, withFlags: false);
    private readonly Dictionary<long, (string Text, GuiComposer Panel)> labels = [];
    private readonly List<(ScentMarker Marker, Box Body)> visible = new(12);
    private readonly List<Box> occupied = new(26);
    private MeshRef? visionConesMesh;
    private MeshRef? visionLinksMesh;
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
        api.Event.RegisterRenderer(this, EnumRenderStage.Opaque, "vsslssmod-scent-world");
        api.Event.RegisterRenderer(this, EnumRenderStage.Ortho, "vsslssmod-scent-labels");
    }

    internal void Update(ScentDebugFrame next)
    {
        if (next.Markers.Length > MaximumDebugMarkers || next.Markers.Length == 0 && next.Status.Length == 0) { Clear(); return; }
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
        if (stage == EnumRenderStage.Opaque)
        {
            DrawWorldPerception(frame.Markers);
            return;
        }
        if (stage != EnumRenderStage.Ortho) return;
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

    private (double X, double Y, double Z) Position(ScentMarker marker)
    {
        if (marker.Self && api.World.Player?.Entity is { } self)
            return (self.Pos.X, self.Pos.InternalY + .38, self.Pos.Z);
        return (marker.X, marker.Y, marker.Z);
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
            if (p.AnimalId != 0 || IsPerception(p.Kind)) continue;
            var (x, y, z) = Position(p);
            var point = Project(x, y, z);
            if (!Visible(point)) continue;
            var sx = X(point); var sy = Y(point);
            var size = MarkerHalfSize(p.Kind, scale);
            render.RenderRectangle(sx - size - 1, sy - size - 1, 56, size*2 + 2, size*2 + 2, ColorUtil.ToRgba(230, 30, 22, 16));
            render.RenderRectangle(sx - size, sy - size, 57, size*2, size*2, p.Color);
            var distance = (sx - mx) * (sx - mx) + (sy - my) * (sy - my);
            if (distance <= best) { hovered = i; best = distance; }
        }
        DrawPanels(data, mx, dt);
    }

    private static bool IsPerception(string kind)
        => kind is "vision-static" or "vision-moving" or "vision-link";

    internal static float MarkerHalfSize(string kind, float scale)
        => (kind == "den" ? 10 : kind is "trail" or "preview" ? 7 : 5) * scale;

    internal static (double X, double Y, double Z) ViewDirection(double bodyYaw, double headYaw, double headPitch)
    {
        var yaw = bodyYaw + headYaw;
        var horizontal = Math.Cos(headPitch);
        return (Math.Sin(yaw) * horizontal, Math.Sin(headPitch), Math.Cos(yaw) * horizontal);
    }

    internal static (double X, double Y, double Z) CameraRelative(double worldX, double worldY, double worldZ, Vec3d camera)
        => (worldX - camera.X, worldY - camera.Y, worldZ - camera.Z);

    internal static (double X, double Y, double Z) CameraRelative(Vec3d world, Vec3d camera)
        => CameraRelative(world.X, world.Y, world.Z, camera);

    internal static (double X, double Y, double Z) AnimalHeadOrigin(EntityAgent animal)
    {
        var pos = animal.Pos;
        if (animal.SelectionBox is { } box)
        {
            var height = Math.Max(.1, box.Y2 - box.Y1);
            var eyeY = animal.LocalEyePos.Y;
            var validEye = double.IsFinite(eyeY) && eyeY >= box.Y1 - .05 && eyeY <= box.Y2 + .05;
            return (pos.X + (box.X1 + box.X2) * .5,
                pos.InternalY + (validEye ? eyeY : box.Y1 + height * .86),
                pos.Z + (box.Z1 + box.Z2) * .5);
        }
        return (pos.X + animal.LocalEyePos.X, pos.InternalY + animal.LocalEyePos.Y,
            pos.Z + animal.LocalEyePos.Z);
    }

    internal readonly record struct ConeGeometry(
        double X, double Y, double Z, double ForwardX, double ForwardY, double ForwardZ,
        double Range, double HalfAngle);

    internal static MeshData BuildConeBatchData(IReadOnlyList<ConeGeometry> cones)
    {
        var mesh = new MeshData(MaximumVisionCones * VisionConeSegments * 3,
            MaximumVisionCones * VisionConeSegments * 3,
            withNormals: false, withUv: false, withRgba: true, withFlags: false);
        FillConeBatchData(mesh, cones);
        return mesh;
    }

    private static void FillConeBatchData(MeshData mesh, IReadOnlyList<ConeGeometry> cones)
    {
        mesh.Clear();
        mesh.SetMode(EnumDrawMode.Triangles);
        var index = 0;
        for (var slot = 0; slot < MaximumVisionCones; slot++)
        {
            var cone = slot < cones.Count ? cones[slot] : default;
            var active = slot < cones.Count;
            AddCone(mesh, ref index, cone.X, cone.Y, cone.Z,
                active ? cone.ForwardX : 0, active ? cone.ForwardY : 0, active ? cone.ForwardZ : 1,
                active ? cone.Range : 0, active ? cone.HalfAngle : .5, VisionConeSegments, active ? (byte)40 : (byte)0);
        }
    }

    internal static bool ShouldDrawAnimalPanel(string kind, string detail)
        => kind.Length == 0 && !string.IsNullOrWhiteSpace(detail);

    private void DrawWorldPerception(ScentMarker[] points)
    {
        if (!points.Any(point => IsPerception(point.Kind))) return;
        var render = api.Render;
        var previous = render.CurrentActiveShader;
        var viewer = api.World.Player!.Entity;
        var camera = viewer.CameraPos;
        Mat4d.Mul(matrix, render.PerspectiveProjectionMat, render.PerspectiveViewMat);
        IShaderProgram? shader = null;
        var pushed = false;
        try
        {
            previous?.Stop();
            render.GlToggleBlend(true);
            render.GLEnableDepthTest();
            render.GlDisableCullFace();
            render.GLDepthMask(false);

            shader = render.GetEngineShader(EnumShaderProgram.Autocamera);
            shader.Use();
            render.GlPushMatrix();
            pushed = true;
            render.GlLoadMatrix(render.CameraMatrixOrigin);
            if (points.Any(point => point.Kind == "vision-link"))
            {
                var linkMeshData = BuildVisionLinksMeshData(points, camera);
                if (linkMeshData.VerticesCount > 0)
                {
                    if (visionLinksMesh == null) visionLinksMesh = render.UploadMesh(linkMeshData);
                    else render.UpdateMesh(visionLinksMesh, linkMeshData);
                    shader.UniformMatrix("projectionMatrix", render.CurrentProjectionMatrix);
                    shader.UniformMatrix("modelViewMatrix", render.CurrentModelviewMatrix);
                    render.RenderMesh(visionLinksMesh);
                }
            }
            coneGeometry.Clear();
            foreach (var marker in points)
            {
                if (marker.AnimalId <= 0 || marker.Kind is not ("vision-static" or "vision-moving")) continue;
                if (coneGeometry.Count >= MaximumVisionCones) break;
                if (marker.Range <= 0) continue;
                if (api.World.GetEntityById(marker.AnimalId) is not EntityAgent animal
                    || animal is EntityPlayer || !animal.Alive || animal.State != EnumEntityState.Active) continue;
                var origin = AnimalHeadOrigin(animal);
                var originX = origin.X;
                var originY = origin.Y;
                var originZ = origin.Z;
                var dx = originX - camera.X;
                var dy = originY - camera.Y;
                var dz = originZ - camera.Z;
                if (dx * dx + dy * dy + dz * dz > 28 * 28 || !Visible(Project(originX, originY, originZ))) continue;
                // Match VS Director's resolver: use the synchronized entity
                // head yaw and pitch fields, not the animation pose blended
                // for rendering. This removes animation-lag from the overlay.
                var direction = ViewDirection(animal.Pos.Yaw, animal.Pos.HeadYaw, animal.Pos.HeadPitch);
                var directionLength = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
                if (!double.IsFinite(directionLength) || directionLength < .01) continue;
                var fx = direction.X / directionLength;
                var fy = direction.Y / directionLength;
                var fz = direction.Z / directionLength;
                var half = Math.Clamp(marker.HalfAngle, .05, Math.PI / 2 - .02);
                // Match the native entity and measuring-rope render paths,
                // which pair CameraMatrixOrigin with camera-relative vertices.
                var relative = CameraRelative(originX, originY, originZ, camera);
                coneGeometry.Add(new(relative.X, relative.Y, relative.Z, fx, fy, fz, marker.Range, half));
            }
            if (coneGeometry.Count > 0)
            {
                FillConeBatchData(coneBatchData, coneGeometry);
                if (visionConesMesh == null) visionConesMesh = render.UploadMesh(coneBatchData);
                else render.UpdateMesh(visionConesMesh, coneBatchData);
                shader.UniformMatrix("projectionMatrix", render.CurrentProjectionMatrix);
                shader.UniformMatrix("modelViewMatrix", render.CurrentModelviewMatrix);
                render.RenderMesh(visionConesMesh);
            }
        }
        finally
        {
            try { if (pushed) render.GlPopMatrix(); }
            finally
            {
                render.GLEnableDepthTest();
                render.GlEnableCullFace();
                render.GLDepthMask(true);
                render.GlToggleBlend(false);
                shader?.Stop();
                previous?.Use();
            }
        }
    }

    internal static MeshData BuildConeMeshData(double range, double halfAngle)
        => BuildConeMeshData(range, halfAngle, 0, 0, 0, 0, 1);

    internal static MeshData BuildConeMeshData(double range, double halfAngle,
        double originX, double originY, double originZ, double directionX, double directionZ)
    {
        const int segments = 24;
        var mesh = new MeshData(segments * 3, segments * 3, withNormals: false, withUv: false, withRgba: true, withFlags: false);
        mesh.SetMode(EnumDrawMode.Triangles);
        var index = 0;
        AddCone(mesh, ref index, originX, originY, originZ, directionX, 0, directionZ, range, halfAngle, segments, 40);
        return mesh;
    }

    private static void AddCone(MeshData mesh, ref int index, double x, double y, double z,
        double forwardX, double forwardY, double forwardZ, double range, double halfAngle, int segments, byte alpha)
    {
        // Draw only the translucent lateral skin of a true 3D cone. The axis
        // follows the animal's facing direction, with the ring in its vertical
        // and horizontal side plane. Depth testing keeps blocks in front.
        var radius = range * Math.Tan(halfAngle);
        var horizontal = Math.Sqrt(forwardX * forwardX + forwardZ * forwardZ);
        var sideX = horizontal > .001 ? forwardZ / horizontal : 1;
        var sideZ = horizontal > .001 ? -forwardX / horizontal : 0;
        var upX = forwardY * sideZ;
        var upY = forwardZ * sideX - forwardX * sideZ;
        var upZ = -forwardY * sideX;
        for (var i = 0; i < segments; i++)
        {
            var a = i * Math.PI * 2 / segments;
            var b = (i + 1) * Math.PI * 2 / segments;
            AddVertex(mesh, x, y, z, 255, 244, 188, alpha); mesh.AddIndex(index++);
            AddConeRimVertex(mesh, ref index, x, y, z, forwardX, forwardY, forwardZ,
                sideX, sideZ, upX, upY, upZ, range, radius, a, alpha);
            AddConeRimVertex(mesh, ref index, x, y, z, forwardX, forwardY, forwardZ,
                sideX, sideZ, upX, upY, upZ, range, radius, b, alpha);
        }
    }

    private static void AddConeRimVertex(MeshData mesh, ref int index, double x, double y, double z,
        double forwardX, double forwardY, double forwardZ, double sideX, double sideZ,
        double upX, double upY, double upZ, double range, double radius, double angle, byte alpha)
    {
        var side = Math.Sin(angle) * radius;
        var up = Math.Cos(angle) * radius;
        AddVertex(mesh, x + forwardX * range + sideX * side + upX * up,
            y + forwardY * range + upY * up,
            z + forwardZ * range + sideZ * side + upZ * up, 255, 244, 188, alpha);
        mesh.AddIndex(index++);
    }

    private static void AddVertex(MeshData mesh, double x, double y, double z, byte r, byte g, byte b, byte a)
    {
        mesh.AddVertexSkipTex((float)x, (float)y, (float)z, 0);
        var offset = (mesh.VerticesCount - 1) * 4;
        mesh.Rgba[offset] = r;
        mesh.Rgba[offset + 1] = g;
        mesh.Rgba[offset + 2] = b;
        mesh.Rgba[offset + 3] = a;
    }

    private static void AddVertex(MeshData mesh, double x, double y, double z, int packedColor)
        => AddVertex(mesh, x, y, z, (byte)ColorUtil.ColorR(packedColor), (byte)ColorUtil.ColorG(packedColor),
            (byte)ColorUtil.ColorB(packedColor), (byte)ColorUtil.ColorA(packedColor));

    private MeshData BuildVisionLinksMeshData(ScentMarker[] points, Vec3d camera)
    {
        var mesh = visionLinkBatchData;
        mesh.Clear();
        mesh.SetMode(EnumDrawMode.Lines);
        var index = 0;
        var linkCount = 0;
        foreach (var marker in points)
        {
            if (marker.Kind != "vision-link") continue;
            if (linkCount >= MaximumVisionLinks) break;
            var startX = marker.X;
            var startY = marker.Y;
            var startZ = marker.Z;
            if (marker.AnimalId > 0)
            {
                if (api.World.GetEntityById(marker.AnimalId) is not EntityAgent animal || !animal.Alive) continue;
                var head = AnimalHeadOrigin(animal);
                startX = head.X;
                startY = head.Y;
                startZ = head.Z;
            }
            var start = CameraRelative(startX, startY, startZ, camera);
            var end = CameraRelative(marker.EndX, marker.EndY, marker.EndZ, camera);
            if (marker.TargetId != 0)
            {
                if (api.World.GetEntityById(marker.TargetId) is not EntityAgent { Alive: true } target
                    || api.World.GetEntityById(marker.AnimalId) is not EntityAgent source
                    || !Visible(Project(startX, startY, startZ))) continue;
                var aim = AnimalHeadOrigin(target);
                var dir = ViewDirection(source.Pos.Yaw, source.Pos.HeadYaw, source.Pos.HeadPitch);
                var dx = aim.X - startX; var dy = aim.Y - startY; var dz = aim.Z - startZ;
                var length = Math.Sqrt(dx*dx + dy*dy + dz*dz);
                var (range, angle) = Server.ScentCoordinator.VisionFor(source.Code);
                if (length > range * 1.05 || dir.X*dx + dir.Y*dy + dir.Z*dz < length * Math.Cos(angle)) continue;
                end = CameraRelative(aim.X, aim.Y, aim.Z, camera);
            }
            AddVertex(mesh, start.X, start.Y, start.Z, marker.Color);
            mesh.AddIndex(index++);
            AddVertex(mesh, end.X, end.Y, end.Z, marker.Color);
            mesh.AddIndex(index++);
            linkCount++;
        }
        // UpdateMesh replaces vertex/color buffers, not index buffers. Keep a
        // fixed line topology and collapse unused links with transparent color
        // so target-count changes cannot leave stale lines on screen.
        while (linkCount++ < MaximumVisionLinks)
        {
            AddVertex(mesh, 0, 0, 0, 0); mesh.AddIndex(index++);
            AddVertex(mesh, 0, 0, 0, 0); mesh.AddIndex(index++);
        }
        return mesh;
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
            if (p.AnimalId == 0 || !ShouldDrawAnimalPanel(p.Kind, p.Detail)
                || api.World.GetEntityById(p.AnimalId) is not { Alive: true, SelectionBox: { } box } a) continue;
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
        // Compose at most two changed overhead textures per frame. Animals
        // closest to the reticle retain priority in crowded herds.
        var focus = screen * .5;
        visible.Sort((a,b) => Math.Abs(a.Body.Mid - focus).CompareTo(Math.Abs(b.Body.Mid - focus)));
        int composed = 0, painted = 0;
        foreach (var (marker, body) in visible)
        {
            if (painted >= 5) break;
            var detail = marker.Detail;
            if (!labels.TryGetValue(marker.AnimalId, out var cached) || cached.Text != detail)
            {
                if (composed >= 2)
                {
                    if (cached.Panel == null) continue;
                    detail = cached.Text;
                }
                else composed++;
            }
            var panel = Panel(marker.AnimalId, detail, true);
            if (PlaceAbove(body, panel.Bounds.OuterWidth, panel.Bounds.OuterHeight, screen, gap, occupied, out var tag))
                { Paint(panel, tag, dt); painted++; }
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
        var font = CairoFont.WhiteSmallText().WithFontSize(overhead ? 13 : detailed ? 15 : 14);
        var lines = text.Split('\n');
        var width = Math.Ceiling(lines.Max(line => font.GetTextExtents(line).XAdvance) / scale) + 6;
        var lineHeight = Math.Ceiling(font.GetFontExtents().Height * font.LineHeightMultiplier / scale) + (overhead ? 0 : 3);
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
        api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
        api.Event.UnregisterRenderer(this, EnumRenderStage.Ortho);
        visionConesMesh?.Dispose();
        visionConesMesh = null;
        visionLinksMesh?.Dispose();
        visionLinksMesh = null;
        Clear();
    }
}
