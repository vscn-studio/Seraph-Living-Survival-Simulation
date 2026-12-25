using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    internal (double Chemical, bool InSmoke) Exposure(EntityPlayer player, bool fallback)
    {
        var pos = player.Pos;
        var eye = new Vec3d(pos.X, pos.InternalY, pos.Z).Add(player.LocalEyePos);
        var chemical = 0d;
        var smoke = false;
        foreach (var source in localSources)
        {
            if (source.Dimension != pos.Dimension || source.DistanceSquared(pos) > 36) continue;
            if (source.Kind == SourceKind.Fire && fallback && !smoke)
            {
                var wind = api.World.BlockAccessor.GetWindSpeedAt(pos.AsBlockPos);
                var radius = 4 * ScentModel.WindMultiplier(pos.X - source.X, pos.Z - source.Z, wind.X, wind.Z);
                if (source.DistanceSquared(pos) <= radius * radius && Reachable(eye, source)) smoke = true;
            }
            if (source.Kind == SourceKind.Chemical && source.Range > chemical && Reachable(eye, source))
                chemical = source.Range;
        }
        return (chemical, smoke);
    }

    private bool Reachable(Vec3d eye, Source source)
    {
        var block = new BlockPos((int)source.X, (int)source.Y, (int)source.Z, source.Dimension);
        var start = eye.AsBlockPos;
        var air = block.UpCopy();
        var registry = api.ModLoader.GetModSystem<RoomRegistry>();
        var room = registry?.GetRoomForPosition(start);
        var origin = registry?.GetRoomForPosition(air);
        if (room?.ExitCount == 0 && !room.Location.Contains(air.X, air.Y, air.Z)
            || origin?.ExitCount == 0 && !origin.Location.Contains(start.X, start.Y, start.Z)) return false;
        return ClearPath(api.World.BlockAccessor, eye, new Vec3d(source.X, air.InternalY + .1, source.Z));
    }

    internal static bool ClearPath(IBlockAccessor blocks, Vec3d eye, Vec3d end, bool collision = false)
    {
        // Traverse each crossed voxel once, including vertical boundaries. Coordinates use InternalY.
        var p = eye.AsBlockPos;
        var finish = end.AsBlockPos;
        p.X = (int)Math.Floor(eye.X); p.Z = (int)Math.Floor(eye.Z);
        finish.X = (int)Math.Floor(end.X); finish.Z = (int)Math.Floor(end.Z);
        if (p.dimension != finish.dimension) return false;
        var dx = end.X - eye.X;
        var dy = end.Y - eye.Y;
        var dz = end.Z - eye.Z;
        static double Step(double d) => d == 0 ? double.PositiveInfinity : Math.Abs(1 / d);
        static double First(double start, double delta) => delta == 0 ? double.PositiveInfinity
            : (Math.Floor(start) + (delta > 0 ? 1 : 0) - start) / delta;
        var tx = First(eye.X, dx);
        var ty = First(eye.Y, dy);
        var tz = First(eye.Z, dz);
        var limit = 384;
        while (!p.Equals(finish))
        {
            if (--limit == 0) return false;
            if (tx <= ty && tx <= tz) { p.X += Math.Sign(dx); tx += Step(dx); }
            else if (ty <= tz) { p.Y += Math.Sign(dy); ty += Step(dy); }
            else { p.Z += Math.Sign(dz); tz += Step(dz); }
            var b = blocks.GetBlock(p);
            if (b.Id != 0 && (collision && b.GetCollisionBoxes(blocks, p) is { Length: > 0 } || b.SideSolid[0] || b.SideSolid[1] || b.SideSolid[2]
                || b.SideSolid[3] || b.SideSolid[4] || b.SideSolid[5])) return false;
        }
        return true;
    }
}
