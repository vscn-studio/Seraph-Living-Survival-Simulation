using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    // Fire blocks and mounted torches have block entities. Index positions, not
    // entity references, and recheck the live block before acting on a sighting.
    private readonly Dictionary<(int Dimension, int X, int Z), HashSet<BlockPos>> fireCells = [];
    private readonly Queue<BlockPos> fireChecks = new();
    private static (int, int, int) FireCell(BlockPos p) => (p.dimension, p.X >> 3, p.Z >> 3);
    private int threatRays, smokeBudget, escapeBudget;
    private bool smokeBound;
    private System.Func<Vec3d,double>? wildlifeSmoke;

    private static Vec3d Eyes(EntityAgent a) => a.Pos.XYZ.Add(0, Math.Max(.3, a.LocalEyePos.Y), 0);

    private void IndexFlame(BlockPos pos)
    {
        var key = FireCell(pos);
        if (!fireCells.TryGetValue(key, out var set)) fireCells[key] = set = [];
        if (set.Contains(pos)) return;
        var copy = pos.Copy();
        set.Add(copy);
        fireChecks.Enqueue(copy);
    }

    private void PrepareHazards()
    {
        threatRays = 120;
        smokeBudget = 208;
        escapeBudget = 100;
        for (var n = Math.Min(fireChecks.Count, 64); n > 0; n--)
        {
            var pos = fireChecks.Dequeue();
            var block = api.World.BlockAccessor.GetBlock(pos);
            if (block.BlockMaterial == EnumBlockMaterial.Fire || LitTorch(block.Code?.Path))
            { fireChecks.Enqueue(pos); continue; }
            var key = FireCell(pos);
            var set = fireCells[key];
            set.Remove(pos);
            if (set.Count == 0) fireCells.Remove(key);
        }
        if (smokeBound) return;
        smokeBound = true;
        try
        {
            var system = api.ModLoader?.Systems?.FirstOrDefault(s => s.GetType().FullName == "RealSmoke.ModSystem");
            if (system?.GetType().GetProperty("SmokeController")?.GetValue(system) is { } controller)
                wildlifeSmoke = MeasuredSmokeAdapter.BindQuery(controller);
        }
        catch (Exception ex) { WarnSource(ex); }
    }

    private double SmokeAt(Vec3d point)
    {
        if (wildlifeSmoke == null || smokeBudget <= 0) return 0;
        smokeBudget--;
        try { return wildlifeSmoke(point); }
        catch (Exception ex) { wildlifeSmoke = null; WarnSource(ex); return 0; }
    }

    internal static bool DangerousHeat(Block b, BlockPos pos, BlockPos receiver, IWorldAccessor world)
    {
        if (b.Id == 0) return false;
        var path = b.Code?.Path;
        if (b.BlockMaterial == EnumBlockMaterial.Fire || path == "ember" || path?.StartsWith("lava-", StringComparison.Ordinal) == true
            || path?.StartsWith("boilingwater-", StringComparison.Ordinal) == true) return true;
        if (b is BlockFirepit || LitTorch(path)) return false;
        return b.GetCollectibleInterface<IHeatSource>()?.GetHeatStrength(world, pos, receiver) >= 8;
    }

    // Both layers matter at the waterline. Never infer heat from brightness.
    private bool Hot(BlockPos at, BlockPos receiver)
    {
        var blocks = api.World.BlockAccessor;
        return DangerousHeat(blocks.GetBlock(at, BlockLayersAccess.Solid), at, receiver, api.World)
            || DangerousHeat(blocks.GetBlock(at, BlockLayersAccess.Fluid), at, receiver, api.World);
    }

    private void CheckGround(EntityAgent a, Mind m, ScentResponse response, double hours, ref Alert alert)
    {
        var p = a.Pos;
        var origin = p.AsBlockPos;
        var blocks = api.World.BlockAccessor;
        // Once the shared ray budget is spent, leave remaining animals to the
        // next sample. This bounds block and smoke queries under large herds.
        if (threatRays <= 0) return;
        var budget = 36;
        for (var x = (origin.X - 6) >> 3; x <= (origin.X + 6) >> 3 && budget > 0; x++)
        for (var z = (origin.Z - 6) >> 3; z <= (origin.Z + 6) >> 3 && budget > 0; z++)
        {
            if (!fireCells.TryGetValue((origin.dimension,x,z), out var set)) continue;
            foreach (var at in set)
            {
                if (--budget < 0 || threatRays <= 0) break;
                var source = new Source(at.X + .5, at.Y + .5, at.Z + .5, at.dimension, SourceKind.Heat, 5.5);
                var d2 = source.DistanceSquared(p);
                if (d2 > 31) continue;
                var b = blocks.GetBlock(at);
                var torch = LitTorch(b.Code?.Path);
                if (torch)
                {
                    var radius = TorchResponse(a.Code.Path, response, m.Courage, m.Appetite, 0, Familiar(a,hours), false, true).Radius;
                    source = source with { Kind = SourceKind.GroundTorch, Range = radius };
                }
                else if (b.BlockMaterial != EnumBlockMaterial.Fire) continue;
                if (d2 > source.Range * source.Range) continue;
                threatRays--;
                if (ClearPath(blocks, Eyes(a), new Vec3d(source.X, at.InternalY + .7, source.Z)))
                    alert.Consider(source, torch ? "Flee" : "Evade", torch ? 4 : 12, Math.Sqrt(d2));
            }
        }

        // Lava, hot liquids and embers need no block entity. Probe the immediate
        // footprint and the next few steps instead of scanning a volume.
        if (threatRays <= 0) return;
        var q = origin.Copy();
        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
            CheckColumn(a, origin, q, origin.X + dx, origin.Z + dz, ref alert);
        var motion = p.Motion;
        var length = Math.Sqrt(motion.X * motion.X + motion.Z * motion.Z);
        if (length > .001)
            for (int i = 2; i <= 6; i++)
                CheckColumn(a, origin, q, (int)Math.Floor(p.X + i * motion.X / length),
                    (int)Math.Floor(p.Z + i * motion.Z / length), ref alert);

        if (p.Dimension == 0 && wildlifeSmoke != null)
        {
            var amount = SmokeAt(Eyes(a));
            if (amount >= 1 || amount >= .5 && m.Alert.Source.Kind == SourceKind.Smoke)
                alert.Consider(new(p.X, p.Y, p.Z, p.Dimension, SourceKind.Smoke, 6), "Evade", 11, 0);
        }
    }

    private void CheckColumn(EntityAgent a, BlockPos origin, BlockPos q, int x, int z, ref Alert alert)
    {
        if (threatRays <= 0) return;
        q.Set(x, origin.Y, z);
        if (!Hot(q, origin) && !Hot(q.Down(), origin)) return;
        var src = new Source(x + .5, q.Y + .5, z + .5, origin.dimension, SourceKind.Heat, 5.5);
        var d = Math.Sqrt(src.DistanceSquared(a.Pos));
        if (d > src.Range || d > 1.2 && (threatRays-- <= 0 ||
            !ClearPath(api.World.BlockAccessor, Eyes(a), new Vec3d(src.X, q.InternalY + 1.08, src.Z)))) return;
        alert.Consider(src, "Evade", 12, d);
    }

    // Pick a traversable side of the fire front, or the least smoky exit.
    // The existing traverser still owns the path, slopes and collision response.
    private Source? EscapePoint(EntityAgent animal, Alert alert)
    {
        var pos = animal.Pos;
        var start = pos.AsBlockPos;
        var blocks = api.World.BlockAccessor;
        var smoke = alert.Source.Kind == SourceKind.Smoke;
        var dx = pos.X - alert.Source.X;
        var dz = pos.Z - alert.Source.Z;
        var side = (animal.EntityId & 1) == 0 ? 1 : -1;
        var along = smoke || dx*dx + dz*dz < .01 ? pos.Yaw : Math.Atan2(dx, dz);
        var best = double.NegativeInfinity;
        Source? exit = null;
        var q = start.Copy();
        ReadOnlySpan<int> turns = [0, 1, -1, 2, -2, 3, -3, 4];
        foreach (var turn in turns)
        {
            if (--escapeBudget < 0) break;
            var angle = along + side * turn * Math.PI / 4;
            var sx = Math.Sin(angle); var sz = Math.Cos(angle);
            for (int step = 1; step <= 6; step++)
            {
                q.Set((int)Math.Floor(pos.X + sx * step), start.Y, (int)Math.Floor(pos.Z + sz * step));
                if (Hot(q, start) || Hot(q.Down(), start)) break;
                if (step < 4 || !blocks.GetBlock(q).SideSolid[BlockFacing.UP.Index]) continue;
                q.Up();
                if (blocks.GetBlock(q).GetCollisionBoxes(blocks, q) is { Length: > 0 }
                    || !ClearPath(blocks, Eyes(animal), new Vec3d(q.X+.5, q.InternalY+.6, q.Z+.5), collision: true)) break;
                var score = step - Math.Abs(turn) * .2;
                if (smoke)
                {
                    if (smokeBudget <= 0) return exit;
                    score -= 8 * SmokeAt(new Vec3d(q.X+.5, q.InternalY + Math.Max(.3,animal.LocalEyePos.Y), q.Z+.5));
                }
                else
                {
                    // Prefer a lateral detour over simply retracing the approach.
                    if (Math.Abs(turn) == 1) score += 1;
                    if (Math.Abs(turn) >= 2) score -= 3;
                }
                if (score > best)
                {
                    best = score;
                    exit = new(q.X+.5, q.Y, q.Z+.5, q.dimension, SourceKind.Search, step);
                }
                break;
            }
        }
        return exit;
    }
}
