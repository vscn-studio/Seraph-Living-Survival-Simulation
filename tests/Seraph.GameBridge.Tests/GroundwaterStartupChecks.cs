using System.Reflection;
using System.Text;
using System.Text.Json;
using Seraph.Core.Framework;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

internal static class GroundwaterStartupChecks
{
    internal static void Run()
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> route) => (T)RoutingProxy.Make(typeof(T), route);
        void Require(bool value, string message) { if (!value) throw new Exception(message); }

        var legacyState = GroundwaterHydrologyModel.Derive(42, 0, 0, 110, .5, 15, AquiferMaterialClass.Gravel);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new {
            Format = "seraph.release.groundwater", Schema = 1,
            Entries = new[] { new { X = 0, Z = 0, Dimension = 0, State = legacyState } }
        });
        var calendarReady = false;
        var hours = 240d;
        var chunkLoaded = false;
        var reads = 0;
        var warnings = 0;
        byte[]? storedBytes = null;
        var sampledBlocks = new List<BlockPos>();
        var sampledClimate = new List<BlockPos>();
        var calendar = Proxy<IGameCalendar>((method, _) => method.Name switch {
            "get_TotalHours" => (object)hours, "get_HoursPerDay" => 24f, _ => throw new Exception(method.Name)
        });
        var loadedChunk = Proxy<IWorldChunk>((_, _) => null);
        var granite = new Block { Code = new AssetLocation("game:rock-granite") };
        var accessor = Proxy<IBlockAccessor>((method, args) => method.Name switch {
            "GetChunkAtBlockPos" => chunkLoaded ? loadedChunk : null,
            "GetTerrainMapheightAt" => 110,
            "GetBlock" => SampleBlock(args!),
            "GetClimateAt" => SampleClimate(args!),
            _ => throw new Exception(method.Name)
        });
        Block SampleBlock(object?[] args)
        {
            sampledBlocks.Add(((BlockPos)args[0]!).Copy());
            return granite;
        }
        ClimateCondition SampleClimate(object?[] args)
        {
            sampledClimate.Add(((BlockPos)args[0]!).Copy());
            return new ClimateCondition { Temperature = 15, Rainfall = .25f, WorldgenRainfall = .5f };
        }
        var world = Proxy<IServerWorldAccessor>((method, _) => method.Name switch {
            "get_Seed" => 42, "get_SeaLevel" => 110, "get_Calendar" => calendarReady ? calendar : null,
            "get_BlockAccessor" => accessor, _ => throw new Exception(method.Name)
        });
        var save = Proxy<ISaveGame>((method, args) => method.Name switch {
            "GetData" => Read(), "StoreData" => Store(args!), _ => throw new Exception(method.Name)
        });
        byte[] Read() { reads++; return bytes; }
        object? Store(object?[] args) { storedBytes = (byte[])args[1]!; return null; }
        var manager = Proxy<IWorldManagerAPI>((method, _) => method.Name == "get_SaveGame" ? save : throw new Exception(method.Name));
        var events = Proxy<IServerEventAPI>((method, _) => method.Name.StartsWith("add_") || method.Name.StartsWith("remove_")
            ? null : throw new Exception(method.Name));
        var logger = Proxy<ILogger>((method, _) => { if (method.Name == "Warning") warnings++; return null; });
        var api = Proxy<ICoreServerAPI>((method, _) => method.Name switch {
            "get_World" => world, "get_WorldManager" => manager, "get_Event" => events, "get_Logger" => logger,
            _ => throw new Exception(method.Name)
        });

        storedBytes = null;
        using (var store = new GroundwaterWorldStore(api))
        {
            Require(reads == 1 && store.PersistedRegionCount == 1 && warnings == 0,
                "Valid legacy groundwater save failed to load before native calendar initialization");
            Require(WorldCalendarTime.Seconds(world) == 0, "Uninitialized calendar advanced aquifer time");
            WorldCalendarTime.Reset(world);
            calendarReady = true;
            Require(WorldCalendarTime.Seconds(world) == 0, "Calendar initialization earned offline time");
            Require(store.Query(new BlockPos(0, 10, 0, 0)) == legacyState,
                "Migrating an absolute legacy state changed its saved aquifer values");
            store.Save();
            Require(storedBytes is not null, "Legacy state conversion was not saved");
        }
        Require(Math.Abs(WorldCalendarTime.Seconds(world)) < 1e-6, "Calendar initialization advanced during migration");
        using (var migrated = JsonDocument.Parse(storedBytes!))
        {
            Require(migrated.RootElement.GetProperty("Schema").GetInt32() == 2,
                "Legacy groundwater state was not written in the sparse schema");
            Require(migrated.RootElement.GetProperty("Entries")[0].TryGetProperty("Delta", out _),
                "Modified legacy state did not migrate to a baseline delta");
        }
        Console.WriteLine("PASS legacy groundwater state migrates lazily to a baseline delta without changing its values");

        hours += .1;
        Require(Math.Abs(WorldCalendarTime.Seconds(world) - 360) < 1e-6,
            "Initialized calendar failed to accumulate elapsed game seconds");
        hours += 100;
        WorldCalendarTime.Reset(world);
        Require(Math.Abs(WorldCalendarTime.Seconds(world) - 360) < 1e-6,
            "Calendar reset earned skipped time");
        Require(GroundwaterWorldStore.SimulatedElapsedSeconds(3600, 0) == 3600,
            "One game hour was not passed to the groundwater model as 3,600 seconds");
        Require(GroundwaterWorldStore.SimulatedElapsedSeconds(9000, 0) == 7200,
            "Groundwater catch-up did not retain the two-hour step bound");
        Console.WriteLine("PASS groundwater model and neighbor exchange use bounded game seconds without extra divisors");

        var goodLegacy = JsonSerializer.SerializeToUtf8Bytes(new {
            Format = "seraph.release.groundwater", Schema = 1,
            Entries = new[] { new { X = 0, Z = 0, Dimension = 0, State = legacyState } }
        });
        var goodDelta = storedBytes!;
        foreach (var invalid in new[] {
            "{}", "null", "{", "{\"Format\":\"seraph.release.groundwater\",\"Entries\":[]}",
            Encoding.UTF8.GetString(goodLegacy).Replace("\"Schema\":1", "\"Schema\":3"),
            Encoding.UTF8.GetString(goodLegacy).Replace("\"Schema\":1", "\"Schema\":1,\"LastRealSecond\":0"),
            Encoding.UTF8.GetString(goodDelta).Replace("\"Schema\":2", "\"Schema\":2,\"LastRealSecond\":0")
        })
        {
            bytes = Encoding.UTF8.GetBytes(invalid);
            var original = (byte[])bytes.Clone();
            storedBytes = null;
            try { using var rejected = new GroundwaterWorldStore(api); throw new Exception("Unsupported aquifer state accepted."); }
            catch (InvalidDataException) { }
            Require(bytes.SequenceEqual(original) && storedBytes is null, "Rejected aquifer bytes changed or were overwritten");
        }
        Console.WriteLine("PASS unsupported, unknown-field and corrupt groundwater saves are rejected without rewriting source data");

        bytes = JsonSerializer.SerializeToUtf8Bytes(new {
            Format = "seraph.release.groundwater", Schema = 1,
            Entries = Enumerable.Range(0, 8342).Select(i => new { X = i, Z = 0, Dimension = 0, State = legacyState }).ToArray()
        });
        storedBytes = null;
        using (var populated = new GroundwaterWorldStore(api))
        {
            Require(populated.PersistedRegionCount == 8342, "Valid 8,342-region save was rejected or truncated");
            Require(populated.ReturnWater(new BlockPos(0, 10, 0, 0), 1) == 1,
                "Actual water return did not modify the groundwater region");
            populated.Save();
        }
        Require(storedBytes is not null, "Updated groundwater delta did not persist");
        using (var document = JsonDocument.Parse(storedBytes!))
        {
            var records = document.RootElement.GetProperty("Entries");
            Require(records.GetArrayLength() == 8342, "Saving the reported 8,342-region state lost records");
            Require(records.EnumerateArray().Count(entry => entry.TryGetProperty("Delta", out _)) == 1,
                "A single modified region did not produce exactly one delta record");
        }
        bytes = storedBytes!;
        using (var reopened = new GroundwaterWorldStore(api))
        {
            Require(reopened.PersistedRegionCount == 8342, "Sparse v2 state did not preserve legacy records on reload");
            var restored = reopened.Query(new BlockPos(0, 10, 0, 0));
            Require(Math.Abs(restored.StorageL - (legacyState.StorageL + 1)) < 1e-5,
                "Persisted storage delta did not restore the returned water amount");
        }
        Console.WriteLine("PASS 8,342 legacy regions migrate losslessly while one changed region is stored as a delta");

        bytes = JsonSerializer.SerializeToUtf8Bytes(new { Format = "seraph.release.groundwater", Schema = 2, Entries = Array.Empty<object>() });
        storedBytes = null;
        sampledBlocks.Clear();
        sampledClimate.Clear();
        using (var readOnly = new GroundwaterWorldStore(api))
        {
            var first = readOnly.Query(new BlockPos(7, 4, 7, 0));
            var firstSamples = sampledBlocks.Take(4).Select(block => block.Y).ToArray();
            var sameRegion = readOnly.Query(new BlockPos(8, 120, 8, 0));
            Require(first == sameRegion, "Vertical query position changed the state of one horizontal aquifer region");
            readOnly.Query(new BlockPos(23, 80, 7, 0));
            var secondSamples = sampledBlocks.Skip(4).Take(4).Select(block => block.Y).ToArray();
            Require(firstSamples.SequenceEqual(new[] { 108, 105, 102, 98 }) && firstSamples.SequenceEqual(secondSamples),
                "Aquifer geology sampling was not anchored to the deterministic terrain surface");
            Require(sampledClimate.Take(2).All(position => position.Y == 110),
                "Baseline and weather sampling used the first query's vertical position");
            for (int i = 0; i < 8193; i++) readOnly.Query(new BlockPos(i * 16, 20, 400_000, 0));
            Require(readOnly.PersistedRegionCount == 0, "Read-only groundwater queries created persistent records");
            Require(readOnly.CachedRegionCount == 8192, "Derived groundwater cache failed to enforce its LRU bound");
            readOnly.Save();
            Require(storedBytes is null, "Read-only groundwater cache was written to the save");
        }
        Console.WriteLine("PASS read-only queries stay transient, use fixed geological samples and evict only derived cache entries");

        bytes = JsonSerializer.SerializeToUtf8Bytes(new { Format = "seraph.release.groundwater", Schema = 2, Entries = Array.Empty<object>() });
        storedBytes = null;
        chunkLoaded = true;
        var evolvedPosition = new BlockPos(80, 20, 80, 0);
        GroundwaterState evolved;
        using (var evolvedStore = new GroundwaterWorldStore(api))
        {
            var initial = evolvedStore.Query(evolvedPosition);
            hours += 1;
            evolved = evolvedStore.Query(evolvedPosition);
            Require(evolved.LastStepSeconds == 3600 && Math.Abs(evolved.StorageL - initial.StorageL) > 1,
                "A one-hour groundwater query did not evolve and persist the basin state");
            Require(evolvedStore.PersistedRegionCount == 1, "Elapsed-time recharge or discharge was not persisted");
            for (int i = 0; i < 8193; i++) evolvedStore.Query(new BlockPos(1_000_000 + i * 16, 20, 500_000, 0));
            Require(evolvedStore.CachedRegionCount == 8192 && evolvedStore.PersistedRegionCount == 1,
                "LRU eviction removed elapsed-time groundwater changes or retained unmodified regions");
            evolvedStore.Save();
        }
        Require(storedBytes is not null, "Elapsed-time groundwater changes were not saved after cache eviction");
        bytes = storedBytes!;
        using (var reopenedEvolved = new GroundwaterWorldStore(api))
        {
            var restored = reopenedEvolved.Query(evolvedPosition);
            Require(Math.Abs(restored.StorageL - evolved.StorageL) < 1e-5
                && Math.Abs(restored.WaterTableDepthM - evolved.WaterTableDepthM) < 1e-5,
                "Elapsed-time groundwater changes were lost when reloading an evicted cache entry");
        }
        Console.WriteLine("PASS elapsed-time groundwater changes persist across cache eviction and reload");

        bytes = JsonSerializer.SerializeToUtf8Bytes(new { Format = "seraph.release.groundwater", Schema = 2, Entries = Array.Empty<object>() });
        storedBytes = null;
        chunkLoaded = false;
        var pair = Enumerable.Range(-100, 200).Select(x => (
            X: x,
            A: GroundwaterHydrologyModel.Derive(42, x, 0, 110, .5, 15, AquiferMaterialClass.FracturedRock, 15),
            B: GroundwaterHydrologyModel.Derive(42, x + 1, 0, 110, .5, 15, AquiferMaterialClass.FracturedRock, 15)))
            .First(candidate => Math.Abs(candidate.A.WaterTableDepthM - candidate.B.WaterTableDepthM) > .1);
        var westPosition = new BlockPos(pair.X * 16 + 8, 20, 8, 0);
        var eastPosition = new BlockPos((pair.X + 1) * 16 + 8, 20, 8, 0);
        using (var timed = new GroundwaterWorldStore(api))
        {
            var westBefore = timed.Query(westPosition);
            var eastBefore = timed.Query(eastPosition);
            var porosity = AquiferMaterials.Properties(AquiferMaterialClass.FracturedRock).DrainablePorosity;
            var rainRecharge = (.5 * 80 + .25 * 240) * (.25 + porosity) / 24;
            var westStep = GroundwaterHydrologyModel.Advance(westBefore, new GroundwaterInputs(
                3600, rainRecharge, 0, westBefore.StorageL / 240, 0, 0, 15, .575,
                eastBefore.WaterTableDepthM, 16)).State;
            var eastStep = GroundwaterHydrologyModel.Advance(eastBefore, new GroundwaterInputs(
                3600, rainRecharge, 0, eastBefore.StorageL / 240, 0, 0, 15, .575,
                westBefore.WaterTableDepthM, 16)).State;
            var expectedExchange = GroundwaterHydrologyModel.Exchange(westStep, eastStep, 3600, 16);
            Require(expectedExchange.AToBL > .000001 || expectedExchange.BToAL > .000001,
                "The adjacent test basins did not produce a measurable groundwater exchange");
            chunkLoaded = true;
            hours += 1;
            var westAfter = timed.Query(westPosition);
            var eastAfter = timed.Query(eastPosition);
            Require(westAfter.LastStepSeconds == 3600 && eastAfter.LastStepSeconds == 3600,
                "One game hour did not reach both adjacent aquifer model steps as 3,600 seconds");
            Require(Math.Abs(westAfter.StorageL - expectedExchange.A.StorageL) < 1e-5
                && Math.Abs(eastAfter.StorageL - expectedExchange.B.StorageL) < 1e-5,
                "A 3,600-second query did not exchange the expected water between adjacent loaded regions");
            Require(westBefore.Validate() is null && eastBefore.Validate() is null
                && westAfter.Validate() is null && eastAfter.Validate() is null,
                "Elapsed-time and neighbor-exchange integration produced invalid aquifer states");
            timed.Save();
            Require(storedBytes is not null, "Changed adjacent groundwater regions were not saved");
            chunkLoaded = false;
        }
        Console.WriteLine("PASS adjacent aquifer updates and exchanges use the same 3,600-second game-time interval");

        storedBytes = null;
        double expectedExtractedStorage;
        using (var extraction = new GroundwaterWorldStore(api))
        {
            var position = new BlockPos(80, 20, 80, 0);
            var before = extraction.Query(position);
            Require(extraction.TryExtract(position, 2), "Valid groundwater extraction was refused");
            var after = extraction.Query(position);
            Require(Math.Abs(after.StorageL - (before.StorageL - 2)) < 1e-6,
                "Groundwater extraction did not update the authoritative aquifer state");
            expectedExtractedStorage = after.StorageL;
            extraction.Save();
            Require(storedBytes is not null, "Extracted groundwater delta was not saved");
        }
        bytes = storedBytes!;
        using (var reopenedExtraction = new GroundwaterWorldStore(api))
        {
            var restored = reopenedExtraction.Query(new BlockPos(80, 20, 80, 0));
            Require(Math.Abs(restored.StorageL - expectedExtractedStorage) < 1e-6,
                "Saved groundwater extraction was lost after reload");
        }
        Console.WriteLine("PASS extraction changes persist independently from the bounded derived-state cache");
    }
}
