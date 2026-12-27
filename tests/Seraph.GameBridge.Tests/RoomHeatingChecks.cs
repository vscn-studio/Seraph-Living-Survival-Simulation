using System.Reflection;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

internal static class RoomHeatingChecks
{
    private sealed class Stone : Block
    {
        public override int GetRetention(BlockPos pos, BlockFacing facing, EnumRetentionType type) => -1;
    }

    // Feed the native room flood fill a 9 x 4 x 3 stone room spanning two chunks,
    // plus a second room just two blocks from the fire on the other side of a wall.
    internal static void Run()
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> route) => (T)RoutingProxy.Make(typeof(T), route);
        var firePos = new BlockPos(24, 40, 10, 0);
        var near = firePos.AddCopy(1, 0, 0);
        var far = firePos.AddCopy(8, 0, 0);
        var neighbor = firePos.AddCopy(-2, 0, 0);
        var air = new Block { SideSolid = new SmallBoolArray(0) };
        var stone = new Stone { BlockId = 1 };
        var pit = new BlockFirepit { BlockId = 2, EntityClass = "Firepit", SideSolid = new SmallBoolArray(0) };
        pit.BlockBehaviors = [new BlockBehaviorHeatSource(pit)];
        var fire = new BlockEntityFirepit { Block = pit, Pos = firePos, fuelBurnTime = 100 };
        Block At(BlockPos p) => p.Equals(firePos) ? pit
            : p.Y is >= 40 and <= 42 && p.Z is >= 9 and <= 12 && (p.X is >= 24 and <= 32 or >= 20 and <= 22)
                ? air : stone;

        var scans = 0;
        object? Walk(object?[] args)
        {
            scans++;
            var low = (BlockPos)args[0]!;
            var high = (BlockPos)args[1]!;
            var visit = (Action<Block, int, int, int>)args[2]!;
            for (int x = low.X; x <= high.X; x++)
            for (int y = low.Y; y <= high.Y; y++)
            for (int z = low.Z; z <= high.Z; z++)
                visit(At(new BlockPos(x, y, z, low.dimension)), x, y, z);
            return null;
        }
        var chunk = Proxy<IWorldChunk>((_, _) => null);
        var blocks = Proxy<ICachingBlockAccessor>((m, a) => m.Name switch {
            "GetBlock" => At((BlockPos)a![0]!),
            "GetBlockEntity" => firePos.Equals(a![0]) ? fire : null,
            "WalkBlocks" => Walk(a!),
            "GetChunkAtBlockPos" => chunk,
            "IsValidPos" or "get_LastChunkLoaded" => true,
            "GetLightLevel" => 0,
            "GetWindSpeedAt" => new Vec3d(), "GetTerrainMapheightAt" => 56, "GetRainMapHeightAt" => 43,
            "GetClimateAt" => new ClimateCondition {
                Temperature = (EnumGetClimateMode)a![1]! == EnumGetClimateMode.WorldGenValues ? 5 : -10
            },
            "Begin" or "Dispose" => null,
            _ => throw new Exception(m.Name)
        });
        var hours = 10d;
        var calendar = Proxy<IGameCalendar>((m, _) => m.Name == "GetSunPosition" ? new Vec3f(0, -1, 0) : hours);
        var world = Proxy<IServerWorldAccessor>((m, _) => m.Name switch {
            "get_BlockAccessor" or "GetCachingBlockAccessor" => blocks,
            "get_Calendar" => calendar, "get_ElapsedMilliseconds" => 1000L, "get_SunBrightness" => 22,
            _ => throw new Exception(m.Name)
        });
        var registry = new RoomRegistry();
        var loader = Proxy<IModLoader>((_, _) => registry);
        var events = Proxy<IServerEventAPI>((_, _) => null);
        var api = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_ModLoader" => loader, "get_Event" => events,
            _ => throw new Exception(m.Name)
        });
        registry.Start(api);
        try
        {
            var first = registry.GetRoomForPosition(far);
            var second = registry.GetRoomForPosition(neighbor);
            if (first.ExitCount != 0 || !first.Contains(firePos) || second.Contains(firePos))
                throw new Exception("Native room detection failed to separate the two chambers.");
            double Air(BlockPos p, double climate) => MicroclimateAdapter.RoomAirTemperature(api, p, climate, new());
            if (Air(far, -10) != -10 || Air(neighbor, -10) != -10) throw new Exception("Unexpected initial room heat.");
            hours += 1;
            var gain = Air(far, -10) + 10;
            if (gain is < 6 or > 6.3 || Math.Abs(Air(near, -12) + 12 - gain) > 1e-9 || Air(neighbor, -10) != -10 || scans != 2)
                throw new Exception($"Native room heating failed across chunks or walls: gain={gain}, scans={scans}.");
            var player = FixturePlayer.Make(new EntityPlayer(), Proxy<IPlayerInventoryManager>((_, _) => null));
            Seraph.Core.State.EnvironmentSample Sample(BlockPos cell)
            {
                player.Entity.Pos.SetPos(cell.X + .5, cell.Y, cell.Z + .5);
                return MicroclimateAdapter.Sample(api, player, new())?.Environment ?? throw new Exception("No player climate.");
            }
            var distant = Sample(far);
            var close = Sample(near);
            var adjacent = Sample(neighbor);
            if (Math.Abs(distant.RoomHeatDeltaC - gain) > 1e-9 || adjacent.RoomHeatDeltaC != 0
                || Math.Abs(distant.AirTemperatureC - adjacent.AirTemperatureC - gain) > 1e-9
                || distant.AirTemperatureC != close.AirTemperatureC || close.RadiantTemperatureC <= distant.RadiantTemperatureC)
                throw new Exception("Underground player samples lost room warmth or distance-dependent radiation.");
            var outdoor = typeof(MicroclimateAdapter).GetMethod("NearbyHeatSourceStrength", BindingFlags.Static | BindingFlags.NonPublic)!;
            if ((double)outdoor.Invoke(null, [world, neighbor])! != 0)
                throw new Exception("Direct firepit radiation passed through a stone wall.");
            Console.WriteLine($"PASS native RoomRegistry: firepit heats both ends of a 9x4x3 stone room by {gain:F2} C in one hour, adjacent chamber unchanged");
        }
        finally { registry.Dispose(); }
    }
}
