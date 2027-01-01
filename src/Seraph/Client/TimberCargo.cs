using Seraph.World;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Seraph.Client;

// Use the game's existing meshes and atlas pages. The tesselator owns their GPU handles.
internal sealed class TimberCargo(ICoreClientAPI api, BlockEntityTimberLine line)
{
    private readonly Matrixf origin = new();
    private readonly Matrixf matrix = new();
    private readonly Dictionary<CollectibleObject, CollectibleObject> models = [];
    private float travel;
    private float previousWork;

    public void Render(float dt, Vec3d camera, IStandardShaderProgram shader, float gateAngle, float speed)
    {
        var stock = line.Inventory;
        var pos = line.Pos;
        origin.Identity().Translate(pos.X + .5 - camera.X, pos.Y - camera.Y, pos.Z + .5 - camera.Z)
            .RotateY(-line.Forward.Index * GameMath.PIHALF);
        if (line.Station == TimberStation.Collector)
        {
            // One visible stack represents the contents. Inspection lists every bin.
            for (int i = 0; i < stock.Count; i++)
            {
                if (stock[i].Itemstack is not { } stored) continue;
                Draw(shader, stored, 0, .70f, 0, .48f, .36f);
                break;
            }
            return;
        }

        var output = stock[1].Itemstack;
        var waiting = output != null;
        if (line.Station == TimberStation.Diverter) origin.RotateY(gateAngle);
        if (stock[0].Empty || line.Work < previousWork) travel = 0;
        previousWork = line.Work;
        if (stock[0].Itemstack is { } input)
        {
            // Interpolate only while the server permits work. A stalled outlet can hold
            // a finished piece and the next input at the same time.
            if (!waiting && speed > .001f) travel += dt * speed;
            travel = Math.Min(line.CycleDuration, Math.Max(line.Work, travel));
            var progress = travel / line.CycleDuration;
            var logs = LoggingTrunks.IsTrunk(input) ? LoggingTrunks.Logs(input)?.StackSize ?? 1 : 1;
            switch (line.Station)
            {
                case TimberStation.Feedrack:
                    Draw(shader, input, 0, .86f, waiting ? .76f : .42f - .84f * progress,
                        waiting ? 1.35f : TrunkLength(logs), .48f);
                    break;
                case TimberStation.Delimber:
                    // Keep the branch-bearing end behind the cutter ring.
                    Draw(shader, input, 0, .875f, waiting ? .76f : .45f - .23f * progress,
                        waiting ? 1.35f : TrunkLength(logs), .48f);
                    break;
                case TimberStation.Crosscut:
                    // The saw plane is local Z=0. Each pass leaves a shorter tail on the infeed.
                    // Even the last piece must reach the feed roller 10/16 behind the blade.
                    var tail = .65f + .68f * (logs - 1) / (logs + 3f);
                    var tip = waiting ? .04f : -.64f;
                    Draw(shader, input, 0, .875f, (tail + tip) / 2, tail - tip, .5f);
                    break;
                default:
                    var offset = line.Station == TimberStation.Diverter ? 0 : .36f - .72f * progress;
                    Draw(shader, input, 0, .86f, waiting ? .26f : offset, waiting ? .43f : .78f, .46f);
                    break;
            }
        }
        if (output != null)
        {
            var longBed = line.Station is TimberStation.Feedrack or TimberStation.Delimber;
            var saw = line.Station == TimberStation.Crosscut;
            float length = longBed ? 1.35f : saw ? .78f : .43f;
            Draw(shader, output, 0, .875f, longBed || saw ? -.76f : -.26f, length, .46f);
        }
        if (stock[2].Itemstack is { } sticks) Draw(shader, sticks, .58f, .19f, 1.25f, .62f, .4f, GameMath.PIHALF);
    }

    private static float TrunkLength(int logs) => 1.32f + .72f * logs / (logs + 4f);

    private CollectibleObject ModelFor(CollectibleObject material)
    {
        if (material is not Block block) return material;
        if (models.TryGetValue(block, out var cached)) return cached;
        var model = block;
        var wood = block.Variant["wood"];
        // Normalize the footprint and facing, keeping the actual wood and branch variant.
        if (wood != null && (block.Code.Domain == "loggingmod" && block.FirstCodePart() == "treetrunk"
            || block.Code.Domain == "game" && block.FirstCodePart() == "log"))
        {
            var size = block.Code.Domain == "loggingmod" ? "md" : "xs";
            var branches = block.Variant["branches"] ?? "no";
            var trunk = api.World.GetBlock(new AssetLocation("loggingmod", $"treetrunk-{wood}-{size}-{branches}-north"));
            if (trunk is { Id: > 0, IsMissing: false }) model = trunk;
        }
        if (model == block && block.Variant["rotation"] is "ud" or "we")
        {
            var horizontal = api.World.GetBlock(block.CodeWithVariant("rotation", "ns"));
            if (horizontal is { Id: > 0, IsMissing: false }) model = horizontal;
        }
        return models[block] = model;
    }

    private void Draw(IStandardShaderProgram shader, ItemStack stack, float x, float y, float z,
        float length, float diameter, float turn = 0)
    {
        if (stack.Collectible == null || stack.Collectible.IsMissing) return;
        var model = ModelFor(stack.Collectible);
        var manager = api.TesselatorManager;
        var mesh = model is Block block ? manager.GetDefaultBlockMeshRef(block) : manager.GetDefaultItemMeshRef(stack.Item);
        if (mesh == null || mesh.Disposed || !mesh.Initialized) return;
        matrix.Set(origin.Values).Translate(x, y, z).RotateY(turn);
        if (model is Block)
        {
            // Logging Expanded's north-facing medium trunk spans Z=0..3, with its base at Y=0.
            var span = model.Code.Domain == "loggingmod" && model.Variant["size"] == "md" ? 3f : 1f;
            matrix.Scale(diameter, diameter, length / span);
            if (line.Station == TimberStation.Delimber && span == 3f)
            {
                // Seat the lower bark corner (3,0) on the roller while centring the
                // trunk at (8,7.5) across the rotating knives. Dimensions are in sixteenths.
                const float roll = 14 * GameMath.DEG2RAD;
                float shift = MathF.Sin(roll) / 16;
                matrix.Translate(7.5f * shift, 5 * shift, 0).RotateZ(roll);
            }
            matrix.Translate(-.5f, 0, -span / 2);
        }
        else
        {
            var flat = model.Code.Path == "stick" || model.Code.Path.StartsWith("plank-", StringComparison.Ordinal);
            if (flat) matrix.RotateY(-GameMath.PI / 4);
            matrix.Scale(length, length, length).Translate(-.5f, model.Code.Path == "firewood" ? -.375f : 0, -.5f);
        }
        shader.ModelMatrix = matrix.Values;
        api.Render.RenderMultiTextureMesh(mesh, "tex");
    }
}
