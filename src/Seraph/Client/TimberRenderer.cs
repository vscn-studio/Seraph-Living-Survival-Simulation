using Seraph.World;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Seraph.Client;

internal sealed class TimberRenderer : IRenderer
{
    private readonly ICoreClientAPI api;
    private readonly BlockEntityTimberLine line;
    private readonly TimberDrive? power;
    private readonly TimberCargo cargo;
    private readonly Matrixf matrix = new();
    private sealed record Part(string Code, string Motion, Vec3f Pivot, MeshData Mesh);
    private readonly Part[] parts;
    private readonly Part[] stationary;
    private int visibleFixings = -1;
    private readonly HashSet<string> visible = [];
    private readonly MultiTextureMeshRef?[] meshes;
    private float previousAngle;
    private float shaftAngle;
    private readonly BeltPath? belt;
    private float beltTravel;
    private float warningTime;
    private SimpleParticleProperties? bearingSmoke;
    private SimpleParticleProperties? bearingSparks;
    private float lift;
    private float gateAngle;
    internal MeshData Frame { get; private set; } = null!;
    public double RenderOrder => .5;
    public int RenderRange => 48;

    public TimberRenderer(ICoreClientAPI api, BlockEntityTimberLine line, TimberDrive? power)
    {
        this.api = api;
        this.line = line;
        this.power = power;
        cargo = new TimberCargo(api, line);
        var block = line.Block;
        var model = ObjectCacheUtil.GetOrCreate(api, "vsslssmod-timber-model-" + block.Variant["kind"], () =>
        {
            var path = new AssetLocation("vsslssmod", "shapes/block/timber/" + block.Variant["kind"] + ".json");
            var shape = Shape.TryGet(api, path).Clone();
            var components = new List<Part>();
            // Top-level groups are named for their part, optionally followed by its motion.
            foreach (var group in shape.Elements)
            {
                if (group.Name == null || group.RotationOrigin is not { Length: 3 } p) continue;
                var name = group.Name.Split('_', 2);
                shape.Elements = [group];
                api.Tesselator.TesselateShape(block, shape, out var mesh);
                var pivot = new Vec3f((float)p[0] / 16, (float)p[1] / 16, (float)p[2] / 16);
                components.Add(new Part(name[0], name.Length == 2 ? name[1] : "", pivot, mesh));
            }
            return components;
        });
        stationary = model.Where(p => p.Motion.Length == 0).ToArray();
        parts = model.Where(p => p.Motion.Length > 0).ToArray();
        meshes = new MultiTextureMeshRef?[parts.Length];
        UpdateFrame();
        api.Event.RegisterRenderer(this, EnumRenderStage.Opaque, "vsslssmod-timber");
        if (power == null) return;
        belt = line.Station switch
        {
            TimberStation.Feedrack => new BeltPath(18, 6),
            TimberStation.Rollers => new BeltPath(5, 3),
            _ => null
        };
        shaftAngle = previousAngle = power.AngleRad;
        lift = line.SawHeight;
        gateAngle = -line.Gate * GameMath.PIHALF;
    }

    internal void UpdateFrame()
    {
        var block = (BlockTimberLine)line.Block;
        if (visibleFixings == line.Fastened && block.Parts.All(code => visible.Contains(code) == line.HasPart(code))) return;
        visibleFixings = line.Fastened;
        visible.Clear();
        foreach (var code in block.Parts.Where(line.HasPart)) visible.Add(code);
        for (int i = 1; i <= line.Fastened; i++) visible.Add("fix" + i);
        var frame = stationary.Single(p => p.Code == "frame").Mesh.Clone();
        foreach (var part in stationary)
            if (visible.Contains(part.Code)) frame.AddMeshData(part.Mesh);
        if (!line.IsAssembled)
        {
            foreach (var part in parts)
                if (visible.Contains(part.Code)) frame.AddMeshData(part.Mesh);
        }
        Frame = FixtureOrientation.Mesh(frame, line.Forward.Index);
        api.World.BlockAccessor.MarkBlockDirty(line.Pos);
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (!line.IsAssembled || (power == null && line.Inventory.Empty)) return;
        var camera = api.World.Player.Entity.CameraPos;
        var pos = line.Pos;
        if (pos.DistanceTo(camera.X, camera.Y, camera.Z) > RenderRange) return;
        if (power?.Overspeed == true) ShowHotBearing(deltaTime);
        else warningTime = 0;
        var render = api.Render;
        var shader = render.PreparedStandardShader(pos.X, pos.Y, pos.Z);
        shader.ViewMatrix = render.CameraMatrixOriginf;
        shader.ProjectionMatrix = render.CurrentProjectionMatrix;
        try
        {
            if (power != null) RenderDrive(deltaTime, camera, shader, power);
            cargo.Render(deltaTime, camera, shader, gateAngle, power?.WorkingSpeed ?? 0);
        }
        finally { shader.Stop(); }
    }

    private void RenderDrive(float deltaTime, Vec3d camera, IStandardShaderProgram shader, TimberDrive power)
    {
        var pos = line.Pos;
        var render = api.Render;
        // Six input turns return the 18-tooth idler, flywheel and cutter ring
        // to their original phase without a jump as the network angle wraps.
        var angle = power.AngleRad;
        var delta = MathF.IEEERemainder(angle - previousAngle, GameMath.TWOPI);
        shaftAngle = (shaftAngle + delta) % (6 * GameMath.TWOPI);
        var workingAngle = shaftAngle * TimberDrive.StepUp;
        previousAngle = angle;
        lift += Math.Clamp(line.SawHeight - lift, -12 * deltaTime, 36 * deltaTime);
        gateAngle += Math.Clamp(-line.Gate * GameMath.PIHALF - gateAngle, -8 * deltaTime, 8 * deltaTime);
        for (var i = 0; i < parts.Length; i++)
        {
            var (_, name, pivot, data) = parts[i];
            var mesh = meshes[i] ??= render.UploadMultiTextureMesh(data.Clone());
            if (name == "splice" && belt != null)
            {
                beltTravel = (beltTravel + delta * BeltPath.Radius) % belt.Spacing;
                for (int j = 0; j < belt.Joints; j++)
                {
                    var (y, z, tilt) = belt.Position(beltTravel + j * belt.Spacing);
                    matrix.Identity().Translate(pos.X - camera.X + .5, pos.Y - camera.Y + y / 16, pos.Z - camera.Z + .5)
                        .RotateY(-line.Forward.Index * GameMath.PIHALF)
                        .Translate(pivot.X - .5f, 0, z / 16).RotateX(tilt);
                    shader.ModelMatrix = matrix.Translate(-pivot.X, -pivot.Y, -pivot.Z).Values;
                    render.RenderMultiTextureMesh(mesh, "tex");
                }
                continue;
            }
            matrix.Identity().Translate(pos.X - camera.X + .5, pos.Y - camera.Y, pos.Z - camera.Z + .5)
                .RotateY(-line.Forward.Index * GameMath.PIHALF)
                .Translate(pivot.X - .5f, pivot.Y, pivot.Z - .5f);
            switch (name)
            {
                case "drive": matrix.RotateY(shaftAngle); break;
                case "counterZ": matrix.RotateZ(shaftAngle); break;
                case "bridge": matrix.RotateZ(line.Station == TimberStation.Crosscut ? -shaftAngle * 12 / 18 : -shaftAngle); break;
                case "lowgear":
                case "wheel": matrix.RotateZ(workingAngle); break;
                case "pinion":
                case "idler": matrix.RotateZ(-workingAngle * 8 / 12); break;
                case "ring": matrix.RotateZ(workingAngle * 2 / 9); break;
                case "sash": matrix.Translate(MathF.Cos(workingAngle) * (3f / 16), lift / 16, 0); break;
                case "lift": matrix.Translate(0, lift / 16, 0); break;
                case "weights": matrix.Translate(0, -lift / 16, 0); break;
                case "liftline": matrix.Scale(1, 1 - lift / 5.25f, 1); break;
                case "fall": matrix.Scale(1, 1 + lift / 16.25f, 1); break;
                case "switch": matrix.RotateY(gateAngle); break;
                default: matrix.RotateX(shaftAngle); break;
            }
            shader.ModelMatrix = matrix.Translate(-pivot.X, -pivot.Y, -pivot.Z).Values;
            render.RenderMultiTextureMesh(mesh, "tex");
        }
    }

    // Mirror the two halves of the belt about the centre of the top run.
    // Straight sections are tangent to three pulleys of equal radius.
    private sealed class BeltPath(float halfSpan, int joints)
    {
        public const float Radius = 1.5f;
        private const float Top = 11.75f;
        private const float Drop = 4.5f;
        private readonly float side = MathF.Sqrt(halfSpan * halfSpan + Drop * Drop);
        private readonly float turn = MathF.PI - MathF.Atan2(Drop, halfSpan);
        private float Length => 2 * (halfSpan + side + MathF.PI * Radius);
        public int Joints => joints;
        public float Spacing => Length / joints;

        public (float y, float z, float tilt) Position(float distance)
        {
            var offset = MathF.IEEERemainder(distance, Length);
            var remaining = Math.Abs(offset) - halfSpan;
            if (remaining <= 0) return (Top + Radius, offset, 0);

            var sign = Math.Sign(offset);
            var theta = Math.Min(turn, remaining / Radius);
            var along = Math.Max(0, remaining - turn * Radius);
            if (along >= side)
            {
                theta = turn + (along - side) / Radius;
                return (Top - Drop + Radius * MathF.Cos(theta), sign * Radius * MathF.Sin(theta), sign * theta);
            }
            var y = Top + Radius * MathF.Cos(theta) - along * Drop / side;
            var z = halfSpan + Radius * MathF.Sin(theta) - along * halfSpan / side;
            return (y, sign * z, sign * theta);
        }
    }

    private void ShowHotBearing(float dt)
    {
        warningTime += dt;
        if (warningTime < .4f) return;
        warningTime = 0;
        var saw = line.Station == TimberStation.Crosscut;
        var forward = line.Forward.Normali;
        var left = (saw ? 15.25 : 15.5) / 16;
        var bearing = line.Pos.ToVec3d().Add(.5 + forward.Z * left - forward.X * 1.125,
            (saw ? 19 : 11.5) / 16, .5 - forward.X * left - forward.Z * 1.125);
        bearingSmoke ??= BlockEntityCoalPile.smokeParticles.Clone(api.World);
        bearingSmoke.MinPos.Set(bearing);
        bearingSmoke.AddPos.Set(.06, .04, .06);
        bearingSmoke.MinQuantity = 1;
        bearingSmoke.AddQuantity = 0;
        api.World.SpawnParticles(bearingSmoke);
        if (api.World.Rand.Next(3) != 0) return;
        bearingSparks ??= BlockEntityCoalPile.smallMetalSparks.Clone(api.World);
        bearingSparks.MinPos.Set(bearing);
        bearingSparks.AddPos.Set(.04, .04, .04);
        bearingSparks.MinQuantity = 2;
        bearingSparks.AddQuantity = 1;
        api.World.SpawnParticles(bearingSparks);
    }

    public void Dispose()
    {
        api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
        foreach (var mesh in meshes) mesh?.Dispose();
    }
}
