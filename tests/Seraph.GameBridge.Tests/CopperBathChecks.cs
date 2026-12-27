using System.Reflection;
using Seraph;
using Seraph.Core.Framework;
using Seraph.World;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

internal static class CopperBathChecks
{
    private sealed class HeatBlock : Block, IHeatSource
    {
        public bool Fail;
        public float Strength = 10;
        public float GetHeatStrength(IWorldAccessor world, BlockPos source, BlockPos receiver)
            => Fail ? throw new InvalidOperationException("Source unavailable") : Strength;
    }

    internal static void Run(string root)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> f) => (T)RoutingProxy.Make(typeof(T), f);
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        var mod = new SeraphModSystem();
        var loader = Proxy<IModLoader>((m, _) => m.Name == "GetModSystem" ? mod : null);
        var chunk = Proxy<IWorldChunk>((_, _) => null);
        var air = new Block { Code = new("game:air") };
        var ice = new Block { BlockMaterial = EnumBlockMaterial.Ice };
        var iceBlocks = new HashSet<BlockPos>();
        var nativeFire = new BlockEntityFirepit { fuelBurnTime = 100, furnaceTemperature = 700 };
        var blockHeat = new HeatBlock { BlockId = 2 };
        var fireBlock = new Block { BlockId = 1, EntityClass = "Firepit" };
        var shadeBlock = new Block { Code = new("game:rock"), LightAbsorption = 15 };
        var anchor = new BlockPos(10, 20, 30, 0);
        BlockPos sourcePos = anchor.DownCopy();
        BlockPos? sunBlock = null;
        bool loaded = true, blockSource = false;
        var scans = 0;
        object? Walk(object?[] args)
        {
            scans++;
            if (loaded && ((BlockPos)args[0]!).X <= sourcePos.X && ((BlockPos)args[1]!).X >= sourcePos.X)
                ((Action<Block, int, int, int>)args[2]!)(blockSource ? blockHeat : fireBlock, sourcePos.X, sourcePos.Y, sourcePos.Z);
            return null;
        }
        int skylight = 31;
        int? unloadedAbove = null;
        var parts = new Dictionary<BlockPos, BlockEntityBathtub>();
        var accessor = Proxy<IBlockAccessor>((m, a) => m.Name switch
        {
            "WalkBlocks" => Walk(a!),
            "GetClimateAt" => new ClimateCondition { Temperature = 20 },
            "GetChunkAtBlockPos" => loaded && (unloadedAbove is null || ((BlockPos)a![0]!).Y < unloadedAbove) ? chunk : null,
            "GetLightLevel" => skylight,
            "GetBlockEntity" => ((BlockPos)a![0]!).Equals(sourcePos) && !blockSource ? nativeFire
                : parts.GetValueOrDefault((BlockPos)a![0]!),
            "GetBlock" => iceBlocks.Contains((BlockPos)a![0]!) ? ice : blockSource && ((BlockPos)a![0]!).Equals(sourcePos) ? blockHeat
                : sunBlock is not null && ((BlockPos)a![0]!).Equals(sunBlock) ? shadeBlock : air,
            "MarkBlockDirty" or "MarkBlockEntityDirty" => null,
            _ => throw new Exception("Unexpected bath accessor: " + m.Name)
        });
        double hours = 10;
        long ms = 0;
        var calendar = Proxy<IGameCalendar>((m, _) => m.Name == "get_TotalHours" ? hours : null);
        var world = Proxy<IWorldAccessor>((m, _) => m.Name switch
        {
            "get_BlockAccessor" => accessor, "get_Side" => EnumAppSide.Server, "get_Calendar" => calendar,
            "get_ElapsedMilliseconds" => ms,
            _ => throw new Exception("Unexpected bath world: " + m.Name)
        });
        var api = Proxy<ICoreAPI>((m, _) => m.Name switch
        {
            "get_World" => world, "get_ModLoader" => loader, "get_Side" => EnumAppSide.Server,
            _ => throw new Exception("Unexpected bath API: " + m.Name)
        });
        var nearbyHeat = typeof(SeraphModSystem).Assembly.GetType("Seraph.Server.MicroclimateAdapter", true)!
            .GetMethod("NearbyHeatSourceStrength", BindingFlags.Static | BindingFlags.NonPublic)!;
        var visibility = nearbyHeat.DeclaringType!.GetMethod("SolarVisibility", BindingFlags.Static | BindingFlags.NonPublic)!;
        double Cooling(double temperature = 35) => Seraph.Server.MicroclimateAdapter.NearbyIceCooling(accessor, anchor, temperature);
        Require(Cooling() == 0, "Cooling with no ice.");
        iceBlocks.Add(anchor.AddCopy(2, 0, 0));
        Require(Cooling() == 1.25, "Ice cooling should fall with distance.");
        loaded = false;
        Require(Cooling() == 0, "Unloaded ice should be ignored.");
        loaded = true;
        iceBlocks.Add(anchor.AddCopy(0, 0, 1));
        iceBlocks.Add(anchor.AddCopy(0, 0, -1));
        Require(Cooling() == 5 && Cooling(2) == 2 && Cooling(-2) == 0, "Ice cooling exceeded limits.");
        iceBlocks.Clear();
        Console.WriteLine("PASS nearby ice cooling, loaded chunks, falloff and maximum");
        double Visible(Vec3f sun) => (double)visibility.Invoke(null, [accessor,
            new Vintagestory.API.MathTools.Vec3d(anchor.X + .5, anchor.Y, anchor.Z + .5), anchor.dimension, sun])!;
        Require(Visible(new Vec3f(0, 1, 0)) == 1, "Open sky was treated as shade.");
        sunBlock = anchor.AddCopy(0, 2, 0);
        Require(Visible(new Vec3f(0, 1, 0)) == 0, "Overhead rock did not block solar exposure.");
        sunBlock = anchor.AddCopy(2, 0, 0);
        Require(Visible(new Vec3f(0, 1, 0)) == 1, "A nearby but off-ray wall incorrectly blocked sunlight.");
        sunBlock = anchor.AddCopy(0, 60, 0);
        Require(Visible(new Vec3f(0, 1, 0)) == 0, "Distant overhead rock did not block sunlight.");
        sunBlock = null;
        skylight = 0;
        Require(Visible(new Vec3f(0, 1, 0)) == 0, "Deep underground skylight did not block solar exposure.");
        unloadedAbove = anchor.Y + 4;
        Require(Visible(new Vec3f(0, 1, 0)) == 0, "An unloaded ray ignored underground skylight.");
        skylight = 31;
        Require(Visible(new Vec3f(0, 1, 0)) == 1, "An unloaded ray incorrectly shaded open skylight.");
        unloadedAbove = null;
        double HeatAt(BlockPos receiver) => (double)nearbyHeat.Invoke(null, [world, receiver])!;
        var close = HeatAt(sourcePos);
        var distant = HeatAt(sourcePos.AddCopy(4, 0, 0));
        Require(close == 10 && distant > 0 && distant < close / 2 && HeatAt(sourcePos.AddCopy(6, 0, 0)) > 0
            && HeatAt(sourcePos.AddCopy(7, 0, 0)) == 0, "Outdoor firepit radiation did not fall off over six blocks.");
        var far = sourcePos.AddCopy(8, 0, 0);
        var room = new Room {
            Location = new Cuboidi(sourcePos.X, sourcePos.Y, sourcePos.Z, far.X, far.Y, far.Z),
            PosInRoom = [255, 1], NonCoolingWallCount = 10
        };
        MicroclimateAdapter.RoomClimate Observe(BlockPos where, bool radiation = true) =>
            MicroclimateAdapter.ObserveRoom(world, room, where, new(), radiation);
        scans = 0;
        Require(Observe(far).BonusC == 0, "First observation credited unobserved heating.");
        hours += .5;
        var distantRoom = Observe(far);
        var nearRoom = Observe(sourcePos);
        Require(scans == 1 && distantRoom.BonusC == 9 && nearRoom.BonusC == distantRoom.BonusC
            && Observe(far, false).BonusC == 9 && nearRoom.RadiantStrength == 10 && distantRoom.RadiantStrength is > 0 and < 4,
            "Room heat depended on player distance, doubled for a bath, or rescanned for each observer.");
        ms += 2100;
        nativeFire.fuelBurnTime = 0;
        hours += 4;
        Require(Math.Abs(Observe(far).BonusC - 4.5) < .01 && Observe(far).RadiantStrength == 0,
            "Extinguished fire did not lose direct heat and retain decaying stored heat.");
        nativeFire.fuelBurnTime = 100;
        room.PosInRoom = [254, 1];
        hours += 4;
        Require(Observe(far).BonusC == 0 && Observe(far).RadiantStrength == 0, "Room mask allowed heat across a wall.");
        room.PosInRoom = [255, 1];
        room.AnyChunkUnloaded = 1;
        Require(!Observe(far).Enclosed && Observe(far).BonusC == 0, "Incomplete room received heating.");
        room.AnyChunkUnloaded = 0;
        room.ExitCount = 1;
        room.NonSkylightCount = 1;
        Require(Observe(far).BonusC == 0 && Observe(far).RadiantStrength == null, "Open shelter kept whole-room heating.");
        blockSource = true;
        Require(HeatAt(sourcePos) == 10, "A block-only heat source was missed.");
        blockHeat.Fail = true;
        Require(HeatAt(sourcePos) == 0, "Broken third-party source escaped heat sampling.");
        blockHeat.Fail = false;
        blockSource = false;
        Console.WriteLine("PASS shared room heat, near and far radiation, cooling, native masks, missing chunks and block heaters");
        var blocks = new Dictionary<string, BlockBathtub>();
        foreach (var code in new[] { "copperbathtub-part", "copperbathtub", "copperbathtub-end" })
        {
            var json = JsonObject.FromJson(File.ReadAllText(Path.Combine(root, $"assets/vsslssmod/blocktypes/{code}.json")));
            blocks[code] = new BlockBathtub { Code = new("vsslssmod:" + code),
                CollisionBoxes = json["collisionboxes"].AsObject<Cuboidf[]>(),
                SelectionBoxes = json["selectionboxes"].AsObject<Cuboidf[]>() };
        }
        var bath = new BlockEntityBathtub { Api = api, Block = blocks["copperbathtub"], Pos = anchor };
        var waterField = typeof(BlockEntityBathtub).GetField("water", hidden)!;
        var tick = typeof(BlockEntityBathtub).GetMethod("TickWaterTreatment", hidden)!;
        var direction = typeof(BlockEntityBathtub).GetProperty("Direction", hidden)!;
        WaterBatch Water() => (WaterBatch)waterField.GetValue(bath)!;
        void Tick() { hours += 30d / 3600; tick.Invoke(bath, null); }
        void Set(double litres = 300, double temperature = 20)
        {
            typeof(BlockEntityBathtub).GetField("lastTreatmentHours", hidden)!.SetValue(bath, hours);
            waterField.SetValue(bath,
            new WaterBatch { VolumeL = litres, TemperatureC = temperature, SaltGramsPerL = 3,
                ChemicalHazardPerL = .2, Turbidity = .1 });
        }
        BlockPos Cell(int d, int n) => d switch
        { 0 => anchor.AddCopy(n, 0, 0), 1 => anchor.AddCopy(0, 0, n),
          2 => anchor.AddCopy(-n, 0, 0), _ => anchor.AddCopy(0, 0, -n) };
        for (int d = 0; d < 4; d++)
        {
            direction.SetValue(bath, d);
            parts.Clear(); parts[anchor] = bath;
            for (int n = -1; n <= 1; n++)
            {
                var code = n switch { -1 => "copperbathtub-part", 1 => "copperbathtub-end", _ => "copperbathtub" };
                var entity = n == 0 ? bath : new BlockEntityBathtub { Api = api, Block = blocks[code], Pos = Cell(d, n) };
                direction.SetValue(entity, d); parts[entity.Pos] = entity;
                var collisions = blocks[code].GetCollisionBoxes(accessor, entity.Pos);
                Require(collisions.Length > 0 && collisions.Min(b => b.Y1) == 0
                    && collisions.Max(b => b.Y2) == .625f, "Copper collision shell is floating or uses the old height.");
                Require(collisions.All(b => !(b.X1 < .5 && b.X2 > .5 && b.Z1 < .5 && b.Z2 > .5 && b.Y1 < .3 && b.Y2 > .3)),
                    "Copper collision shell blocks the bathing interior.");
                sourcePos = Cell(d, n).DownCopy(); Set(); Tick();
                Require(Water().TemperatureC > 20.45 && Water().VolumeL == 300,
                    $"Native firepit failed to heat full bath in direction {d}, cell {n}.");
                Require(Water().SaltGramsPerL == 3 && Water().ChemicalHazardPerL == .2 && Water().Turbidity == .1,
                    "Bath heating removed non-microbial contamination.");
            }
        }
        sourcePos = anchor.DownCopy();
        Set(); tick.Invoke(bath, null);
        Require(Water().TemperatureC == 20, "Paused calendar still heated the bath.");
        nativeFire.furnaceTemperature = 300; Set(); Tick(); var lowRise = Water().TemperatureC;
        nativeFire.furnaceTemperature = 700; Set(); Tick();
        Require(Water().TemperatureC > lowRise, "Native furnace temperature did not affect heating.");
        var rate = typeof(BlockEntityBathtub).GetField("heatingRateCPerHour", hidden)!;
        Require((double)rate.GetValue(bath)! > 50, "Current bath heating rate was not published.");
        Set(40); Tick(); var smallRise = Water().TemperatureC - 20;
        Set(300); Tick();
        Require(smallRise / (Water().TemperatureC - 20) is > 6 and < 7.5,
            "Heating must account for the actual water volume.");
        for (int i = 0; i < 19; i++) Tick();
        Require(Water().TemperatureC > 28, "A burning firepit should visibly warm a full bath over ten minutes.");
        nativeFire.fuelBurnTime = 0;
        Set(300, 40); Tick();
        Require(Water().TemperatureC < 40, "Extinguished firepit kept heating water.");
        nativeFire.fuelBurnTime = 100;
        loaded = false; Set(); Tick();
        Require(Water().TemperatureC == 20, "Unloaded heat source was sampled.");
        loaded = true; sourcePos = anchor.AddCopy(3, -1, 0); Set(); Tick();
        Require(Water().TemperatureC == 20, "A fire outside the footprint directly heated the bath.");
        sourcePos = anchor.DownCopy(); blockSource = true; Set(); Tick();
        Require(Water().TemperatureC > 20, "Block-level IHeatSource was ignored.");
        blockHeat.Fail = true; Set(); Tick();
        Require(Water().TemperatureC == 20, "Failed third-party heat source corrupted water.");
        blockHeat.Fail = false; blockHeat.Strength = float.NaN; Set(); Tick();
        Require(Water().TemperatureC == 20, "Invalid heat strength corrupted water.");
        blockHeat.Strength = 10; Set(40, 99.9); Tick();
        Require(Water().TemperatureC == 100, "Bath temperature exceeded boiling or failed to reach it.");
        var saved = new TreeAttribute(); bath.ToTreeAttributes(saved);
        var restored = new BlockEntityBathtub { Block = bath.Block, Pos = anchor };
        restored.FromTreeAttributes(saved, world);
        Require((double)rate.GetValue(restored)! == saved.GetDouble("heatingRateCPerHour"), "Bath rate did not synchronize with the water temperature.");
        Require(((WaterBatch)waterField.GetValue(restored)!).TemperatureC == 100, "Heated bath lost its temperature on reload.");
        bath.Block = new BlockBathtub { Code = new("vsslssmod:bathtub") };
        Set(200); Tick();
        Require(Water().TemperatureC == 20, "Wooden bath gained copper conduction.");
        bath.Block = blocks["copperbathtub-part"]; Set(); Tick();
        Require(Water().TemperatureC == 20, "A companion independently heated the shared reservoir.");
        Console.WriteLine("PASS grounded copper collision shells, native firepit heating under all cells/directions, water mass, cooling, source failures and temperature persistence");
    }
}
