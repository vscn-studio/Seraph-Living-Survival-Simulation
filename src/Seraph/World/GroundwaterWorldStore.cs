using System.Text.Json;
using System.Text.Json.Serialization;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Seraph.World;

/// <summary>Server-only sparse persistence for modified aquifer regions.</summary>
internal sealed class GroundwaterWorldStore : IDisposable
{
    private const string SaveKey = "vsslssmod:groundwater-v1";
    private const int SaveSchema = 2;
    private const int MaxCachedRegions = 8192;
    private const int MaxLoadedRegions = 200_000;
    private const int MaxSaveBytes = 64_000_000;
    private const double DeltaEpsilon = 1e-6;
    private static readonly JsonSerializerOptions strictJson = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly ICoreServerAPI api;
    private readonly Dictionary<RegionKey, Entry> entries = new();
    private readonly LinkedList<RegionKey> accessOrder = new();
    // Schema 1 stored every queried region as an absolute state. Keep untouched legacy
    // records until their baseline can be derived from the live world on first access.
    private readonly Dictionary<RegionKey, GroundwaterState> legacyStates = new();
    // Only physical differences from the deterministic baseline are persisted in schema 2.
    private readonly Dictionary<RegionKey, GroundwaterDelta> persistedDeltas = new();
    private readonly long worldSeed;
    private bool dirty;
    private bool saveLimitWarningReported;

    private readonly record struct RegionKey(int X, int Z, int Dimension);
    private sealed class Entry
    {
        public GroundwaterState Baseline { get; set; }
        public GroundwaterState State { get; set; }
        public double LastGameSecond { get; set; }
        public LinkedListNode<RegionKey>? AccessNode { get; set; }
    }
    private readonly record struct GroundwaterDelta(
        AquiferMaterialClass? MaterialOverride,
        double CapacityDeltaL,
        double StorageDeltaL,
        double WaterTableDepthDeltaM,
        double SalinityDeltaGPerL,
        double TemperatureDeltaC)
    {
        public bool HasChange => MaterialOverride.HasValue || Math.Abs(CapacityDeltaL) > DeltaEpsilon
            || Math.Abs(StorageDeltaL) > DeltaEpsilon || Math.Abs(WaterTableDepthDeltaM) > DeltaEpsilon
            || Math.Abs(SalinityDeltaGPerL) > DeltaEpsilon || Math.Abs(TemperatureDeltaC) > DeltaEpsilon;

        public string? Validate() => (MaterialOverride is { } material && !Enum.IsDefined(typeof(AquiferMaterialClass), material))
            || !Finite(CapacityDeltaL, 1e12) || !Finite(StorageDeltaL, 1e12)
            || !Finite(WaterTableDepthDeltaM, 200) || !Finite(SalinityDeltaGPerL, 400)
            || !Finite(TemperatureDeltaC, 190) ? "Invalid groundwater delta." : null;

        private static bool Finite(double value, double maximum)
            => double.IsFinite(value) && Math.Abs(value) <= maximum;
    }
    private sealed class SaveEnvelopeHeader
    {
        public string Format { get; set; } = "";
        public int Schema { get; set; }
        public JsonElement Entries { get; set; }
    }
    private sealed class SaveEnvelopeV1
    {
        public string Format { get; set; } = "";
        public int Schema { get; set; }
        public List<SaveEntryV1?>? Entries { get; set; }
    }
    private sealed class SaveEntryV1
    {
        public int X { get; set; }
        public int Z { get; set; }
        public int Dimension { get; set; }
        public GroundwaterState State { get; set; }
    }
    private sealed class SaveEnvelopeV2
    {
        [JsonRequired]
        public string Format { get; set; } = "seraph.release.groundwater";
        [JsonRequired]
        public int Schema { get; set; } = SaveSchema;
        [JsonRequired]
        public List<SaveEntryV2> Entries { get; set; } = [];
    }
    private sealed class SaveEntryV2
    {
        public int X { get; set; }
        public int Z { get; set; }
        public int Dimension { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public GroundwaterState? State { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public GroundwaterDelta? Delta { get; set; }
    }
    private readonly record struct TerrainMetrics(double SurfaceM, double DepressionM, double SlopeMPerM);

    internal GroundwaterWorldStore(ICoreServerAPI api)
    {
        this.api = api;
        worldSeed = api.World.Seed;
        Load();
        api.Event.ChunkColumnLoaded += Loaded;
        api.Event.ChunkColumnUnloaded += Unloaded;
    }

    private void Loaded(Vec2i coordinate, IWorldChunk[] chunks) => ResetColumn(coordinate.X, coordinate.Y);
    private void Unloaded(Vec3i coordinate) => ResetColumn(coordinate.X, coordinate.Z);
    private void ResetColumn(int x, int z)
    {
        var now = WorldCalendarTime.Seconds(api.World);
        foreach (var pair in entries)
            if ((pair.Key.X >> 1) == x && (pair.Key.Z >> 1) == z)
            {
                pair.Value.LastGameSecond = now;
                Touch(pair.Key, pair.Value);
            }
    }

    public void Dispose()
    {
        Save();
        api.Event.ChunkColumnLoaded -= Loaded;
        api.Event.ChunkColumnUnloaded -= Unloaded;
    }

    internal int PersistedRegionCount => legacyStates.Count + persistedDeltas.Count;
    internal int CachedRegionCount => entries.Count;

    internal static double SimulatedElapsedSeconds(double now, double previous)
        => Math.Clamp(now - previous, 0, 7200);

    internal GroundwaterState Query(BlockPos pos)
    {
        var key = Key(pos);
        var now = WorldCalendarTime.Seconds(api.World);
        var entry = GetEntry(key, pos, now);
        var elapsedSeconds = SimulatedElapsedSeconds(now, entry.LastGameSecond);
        if (api.World.BlockAccessor.GetChunkAtBlockPos(pos) is null)
        {
            entry.LastGameSecond = now;
            return entry.State;
        }
        if (elapsedSeconds > 0)
        {
            Advance(key, entry, pos, elapsedSeconds);
            ExchangeLoadedNeighbors(key, entry, pos, now, elapsedSeconds);
        }
        return entry.State;
    }

    internal bool TryExtract(BlockPos pos, double amountL) => TryExtract(pos, amountL, out _);

    internal double ReturnWater(BlockPos pos, double amountL)
    {
        var key = Key(pos);
        var state = PrepareForMutation(key, pos);
        var entry = entries[key];
        var returned = Math.Clamp(amountL, 0, Math.Max(0, state.CapacityL - state.StorageL));
        if (returned <= 0) return 0;
        entry.State = state with { StorageL = state.StorageL + returned };
        PersistIfChanged(key, entry);
        return returned;
    }

    internal bool TryExtract(BlockPos pos, double amountL, out Action rollback)
    {
        rollback = () => { };
        if (!double.IsFinite(amountL) || amountL <= 0) return false;
        var key = Key(pos);
        var before = PrepareForMutation(key, pos);
        if (before.StorageL < amountL) return false;
        var entry = entries[key];
        var ecologyRollback = WaterQuality.ExtractionRollback(api.World, pos);
        var restored = false;
        rollback = () =>
        {
            if (restored) return;
            restored = true;
            entry.State = before;
            PersistIfChanged(key, entry);
            ecologyRollback();
        };
        entry.State = before with { StorageL = before.StorageL - amountL };
        WaterQuality.RecordExtraction(api.World, pos, amountL);
        PersistIfChanged(key, entry);
        return true;
    }

    internal void Save()
    {
        if (!dirty) return;
        int recordCount = legacyStates.Count + persistedDeltas.Count;
        var bytes = Serialize();
        if (recordCount > MaxLoadedRegions || bytes.Length > MaxSaveBytes)
        {
            if (!saveLimitWarningReported)
            {
                saveLimitWarningReported = true;
                api.Logger.Warning("[vsslssmod] Groundwater save exceeds its safety bounds; existing saved data was preserved.");
            }
            return;
        }
        api.WorldManager.SaveGame.StoreData(SaveKey, bytes);
        dirty = false;
        saveLimitWarningReported = false;
    }

    private byte[] Serialize()
    {
        var envelope = new SaveEnvelopeV2
        {
            Entries = legacyStates.OrderBy(pair => pair.Key.Dimension).ThenBy(pair => pair.Key.X).ThenBy(pair => pair.Key.Z)
                .Select(pair => new SaveEntryV2
                {
                    X = pair.Key.X, Z = pair.Key.Z, Dimension = pair.Key.Dimension, State = pair.Value
                })
                .Concat(persistedDeltas.OrderBy(pair => pair.Key.Dimension).ThenBy(pair => pair.Key.X).ThenBy(pair => pair.Key.Z)
                    .Select(pair => new SaveEntryV2
                    {
                        X = pair.Key.X, Z = pair.Key.Z, Dimension = pair.Key.Dimension, Delta = pair.Value
                    }))
                .ToList()
        };
        return JsonSerializer.SerializeToUtf8Bytes(envelope);
    }

    private Entry GetEntry(RegionKey key, BlockPos pos, double now)
    {
        if (entries.TryGetValue(key, out var cached))
        {
            Touch(key, cached);
            return cached;
        }
        var baseline = Derive(key, pos);
        var state = baseline;
        if (legacyStates.TryGetValue(key, out var legacy))
        {
            state = legacy;
            PersistIfChanged(key, baseline, state);
        }
        else if (persistedDeltas.TryGetValue(key, out var delta))
        {
            state = ApplyDelta(baseline, delta);
        }
        var entry = new Entry { Baseline = baseline, State = state, LastGameSecond = now };
        entries[key] = entry;
        Touch(key, entry);
        TrimCache();
        return entry;
    }

    private GroundwaterState PrepareForMutation(RegionKey key, BlockPos pos)
    {
        var now = WorldCalendarTime.Seconds(api.World);
        var entry = GetEntry(key, pos, now);
        if (api.World.BlockAccessor.GetChunkAtBlockPos(pos) is null)
        {
            entry.LastGameSecond = now;
            return entry.State;
        }
        var elapsedSeconds = SimulatedElapsedSeconds(now, entry.LastGameSecond);
        if (elapsedSeconds > 0) Advance(key, entry, pos, elapsedSeconds);
        ExchangeLoadedNeighbors(key, entry, pos, now, elapsedSeconds);
        return entry.State;
    }

    private void PersistIfChanged(RegionKey key, Entry entry)
        => PersistIfChanged(key, entry.Baseline, entry.State);

    private void PersistIfChanged(RegionKey key, GroundwaterState baseline, GroundwaterState state)
    {
        var delta = CreateDelta(baseline, state);
        bool removedLegacy = legacyStates.Remove(key);
        if (delta is { HasChange: true } changed)
        {
            bool changedRecord = !persistedDeltas.TryGetValue(key, out var previous) || previous != changed;
            persistedDeltas[key] = changed;
            dirty |= removedLegacy || changedRecord;
        }
        else
        {
            dirty |= removedLegacy || persistedDeltas.Remove(key);
        }
    }

    private static GroundwaterDelta? CreateDelta(GroundwaterState baseline, GroundwaterState state)
    {
        var delta = new GroundwaterDelta(
            state.Material == baseline.Material ? null : state.Material,
            Clean(state.CapacityL - baseline.CapacityL),
            Clean(state.StorageL - baseline.StorageL),
            Clean(state.WaterTableDepthM - baseline.WaterTableDepthM),
            Clean(state.SalinityGPerL - baseline.SalinityGPerL),
            Clean(state.TemperatureC - baseline.TemperatureC));
        return delta.HasChange ? delta : null;
    }

    private static double Clean(double value) => Math.Abs(value) <= DeltaEpsilon ? 0 : value;

    private static GroundwaterState ApplyDelta(GroundwaterState baseline, GroundwaterDelta delta)
    {
        if (delta.Validate() is { } error) throw new InvalidDataException(error);
        var state = new GroundwaterState(
            delta.MaterialOverride ?? baseline.Material,
            baseline.StorageL + delta.StorageDeltaL,
            baseline.CapacityL + delta.CapacityDeltaL,
            baseline.WaterTableDepthM + delta.WaterTableDepthDeltaM,
            baseline.FlowLPerDay,
            baseline.SalinityGPerL + delta.SalinityDeltaGPerL,
            baseline.TemperatureC + delta.TemperatureDeltaC,
            0, 0, 0);
        if (state.Validate() is { } stateError) throw new InvalidDataException(stateError);
        return state;
    }

    private void Touch(RegionKey key, Entry entry)
    {
        if (entry.AccessNode is { } previous) accessOrder.Remove(previous);
        entry.AccessNode = accessOrder.AddLast(key);
    }

    private void TrimCache()
    {
        while (entries.Count > MaxCachedRegions && accessOrder.First is { } oldest)
        {
            accessOrder.RemoveFirst();
            if (entries.Remove(oldest.Value, out var entry)) entry.AccessNode = null;
        }
    }

    private static RegionKey Key(BlockPos pos) => new(pos.X >> 4, pos.Z >> 4, pos.dimension);

    private static BlockPos RegionCenter(RegionKey key, int y) => new(key.X * 16 + 8, y, key.Z * 16 + 8, key.Dimension);

    private GroundwaterState Derive(RegionKey key, BlockPos pos)
    {
        // Every position in one 16x16 cell samples the same canonical center and depth.
        var center = RegionCenter(key, pos.Y);
        var accessor = api.World.BlockAccessor;
        var surface = accessor.GetTerrainMapheightAt(center);
        center.Set(center.X, surface, center.Z);
        var material = ClassifyAquifer(accessor, center, surface);
        var climate = accessor.GetClimateAt(center, EnumGetClimateMode.WorldGenValues);
        var rainfall = LongTermRainfall(climate);
        var temperature = climate is { Temperature: var temp } && float.IsFinite(temp) ? temp : 15;
        var terrain = TerrainAt(center, surface);
        var elevationAboveSea = Math.Clamp(surface - api.World.SeaLevel, -64, 160);
        var thickness = Math.Clamp(7 + rainfall * 14 + Math.Clamp((elevationAboveSea + 32) / 160d, 0, 1) * 5
            + terrain.DepressionM * 0.5 - terrain.SlopeMPerM * 20, 5, 32);
        return GroundwaterHydrologyModel.Derive(worldSeed, key.X, key.Z, surface, rainfall,
            temperature, material, thickness);
    }

    private void Advance(RegionKey key, Entry entry, BlockPos pos, double elapsedSeconds)
    {
        if (elapsedSeconds <= 0) return;
        var accessor = api.World.BlockAccessor;
        var center = RegionCenter(key, pos.Y);
        var surface = accessor.GetTerrainMapheightAt(center);
        center.Set(center.X, surface, center.Z);
        var climate = accessor.GetClimateAt(center, EnumGetClimateMode.NowValues);
        var longTermRainfall = LongTermRainfall(climate);
        var currentRainfall = climate is { Rainfall: var rain } && float.IsFinite(rain) ? Math.Clamp(rain, 0, 1) : longTermRainfall;
        var temperature = climate is { Temperature: var temp } && float.IsFinite(temp) ? temp : entry.State.TemperatureC;
        var terrain = TerrainAt(center, surface);
        var porosity = AquiferMaterials.Properties(entry.State.Material).DrainablePorosity;
        var elapsedDays = elapsedSeconds / 86400d;
        // WorldgenRainfall is the stable climate input; Rainfall is the current weather event.
        // These are gameplay calibration volumes, not a claim of real-world hydrologic units.
        var rainRecharge = (longTermRainfall * 80 + currentRainfall * 240) * (0.25 + porosity) * elapsedDays;
        var riverRecharge = (longTermRainfall * 30 + currentRainfall * 120)
            * Math.Clamp(terrain.DepressionM / 6d, 0, 1) * (0.25 + porosity) * elapsedDays;
        var ecologicalRecharge = WaterQuality.RegionAt(api.World, center).RechargeMultiplier;
        rainRecharge *= ecologicalRecharge;
        riverRecharge *= ecologicalRecharge;
        var springFactor = Math.Clamp(terrain.SlopeMPerM * 5 + Math.Max(0, surface - api.World.SeaLevel) / 200d, 0, 1);
        var neighbourDepth = NeighbourDepth(key, entry.State.WaterTableDepthM);
        var step = GroundwaterHydrologyModel.Advance(entry.State, new GroundwaterInputs(
            elapsedSeconds, rainRecharge, riverRecharge, entry.State.StorageL * elapsedSeconds / 864000d,
            Math.Max(0, entry.State.StorageL / entry.State.CapacityL - 0.55) * springFactor * 70 * elapsedDays,
            0, temperature,
            Math.Clamp(0.25 + longTermRainfall * 0.65, 0, 1), neighbourDepth, 16));
        entry.State = step.State;
        entry.LastGameSecond += elapsedSeconds;
        PersistIfChanged(key, entry);
    }

    private void ExchangeLoadedNeighbors(RegionKey key, Entry entry, BlockPos pos, double now, double elapsedSeconds)
    {
        if (elapsedSeconds <= 0) return;
        // Only cells already observed or persistently modified participate. The cache
        // holds derived neighbors temporarily, while the persistent delta map stays lossless.
        foreach (var (dx, dz) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
        {
            var neighborKey = new RegionKey(key.X + dx, key.Z + dz, key.Dimension);
            var neighborPos = pos.Copy().Set(pos.X + dx * 16, pos.Y, pos.Z + dz * 16);
            if (!entries.TryGetValue(neighborKey, out var neighbor))
            {
                // Restore a previously changed region after LRU eviction. Untouched
                // baseline-only neighbors remain absent until they are queried.
                if (!legacyStates.ContainsKey(neighborKey) && !persistedDeltas.ContainsKey(neighborKey)) continue;
                neighbor = GetEntry(neighborKey, neighborPos, now);
            }
            if (api.World.BlockAccessor.GetChunkAtBlockPos(neighborPos) is null) continue;
            var neighborElapsed = SimulatedElapsedSeconds(now, neighbor.LastGameSecond);
            if (neighborElapsed > 0) Advance(neighborKey, neighbor, neighborPos, neighborElapsed);
            var exchangeElapsed = Math.Min(elapsedSeconds, neighborElapsed);
            if (exchangeElapsed <= 0) continue;
            var transfer = GroundwaterHydrologyModel.Exchange(entry.State, neighbor.State, exchangeElapsed, 16);
            if (transfer.AToBL <= DeltaEpsilon && transfer.BToAL <= DeltaEpsilon) continue;
            entry.State = transfer.A;
            neighbor.State = transfer.B;
            PersistIfChanged(key, entry);
            PersistIfChanged(neighborKey, neighbor);
        }
    }

    private double NeighbourDepth(RegionKey key, double fallback)
    {
        var best = fallback;
        var difference = 0d;
        foreach (var (dx, dz) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
        {
            if (!entries.TryGetValue(new RegionKey(key.X + dx, key.Z + dz, key.Dimension), out var neighbour)) continue;
            var delta = Math.Abs(neighbour.State.WaterTableDepthM - fallback);
            if (delta > difference) { difference = delta; best = neighbour.State.WaterTableDepthM; }
        }
        return best;
    }

    private static AquiferMaterialClass ClassifyAquifer(IBlockAccessor accessor, BlockPos center, int surface)
    {
        var samples = new[] { 2, 5, 8, 12 }
            .Select(offset => accessor.GetBlock(center.Copy().Set(center.X, Math.Max(1, surface - offset), center.Z)))
            .Select(block => Classify(block.Code?.Path ?? ""))
            .GroupBy(material => material)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => AquiferMaterials.Properties(group.Key).HydraulicConductivityMPerDay)
            .FirstOrDefault();
        return samples?.Key ?? AquiferMaterialClass.FracturedRock;
    }

    private TerrainMetrics TerrainAt(BlockPos pos, double surface)
    {
        var accessor = api.World.BlockAccessor;
        var north = accessor.GetTerrainMapheightAt(pos.Copy().Set(pos.X, pos.Y, pos.Z - 16));
        var south = accessor.GetTerrainMapheightAt(pos.Copy().Set(pos.X, pos.Y, pos.Z + 16));
        var west = accessor.GetTerrainMapheightAt(pos.Copy().Set(pos.X - 16, pos.Y, pos.Z));
        var east = accessor.GetTerrainMapheightAt(pos.Copy().Set(pos.X + 16, pos.Y, pos.Z));
        var average = (north + south + west + east) / 4d;
        var depression = Math.Max(0, average - surface);
        var slope = Math.Max(Math.Abs(east - west), Math.Abs(south - north)) / 32d;
        return new(surface, depression, Math.Clamp(slope, 0, 4));
    }

    private static double LongTermRainfall(ClimateCondition? climate)
    {
        if (climate is { WorldgenRainfall: var baseline } && float.IsFinite(baseline)) return Math.Clamp(baseline, 0, 1);
        if (climate is { Rainfall: var current } && float.IsFinite(current)) return Math.Clamp(current, 0, 1);
        return 0.5;
    }

    private static AquiferMaterialClass Classify(string path)
    {
        if (path.Contains("gravel", StringComparison.OrdinalIgnoreCase) || path.Contains("conglomerate", StringComparison.OrdinalIgnoreCase)) return AquiferMaterialClass.Gravel;
        if (path.Contains("sand", StringComparison.OrdinalIgnoreCase)) return path.Contains("fine", StringComparison.OrdinalIgnoreCase) ? AquiferMaterialClass.FineSand : AquiferMaterialClass.CoarseSand;
        if (path.Contains("clay", StringComparison.OrdinalIgnoreCase)) return AquiferMaterialClass.Clay;
        if (path.Contains("silt", StringComparison.OrdinalIgnoreCase) || path.Contains("soil", StringComparison.OrdinalIgnoreCase)) return AquiferMaterialClass.Silt;
        if (path.Contains("granite", StringComparison.OrdinalIgnoreCase) || path.Contains("rock", StringComparison.OrdinalIgnoreCase)) return AquiferMaterialClass.FracturedRock;
        return AquiferMaterialClass.FracturedRock;
    }

    private void Load()
    {
        try
        {
            var bytes = api.WorldManager.SaveGame.GetData(SaveKey);
            if (bytes is null) return;
            if (bytes.Length is 0 or > MaxSaveBytes) throw new InvalidDataException("Invalid groundwater save length.");
            var header = JsonSerializer.Deserialize<SaveEnvelopeHeader>(bytes, strictJson);
            if (header?.Format != "seraph.release.groundwater" || header.Entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Unsupported or invalid groundwater save header.");
            if (header.Schema == 1) LoadLegacyV1(bytes);
            else if (header.Schema == SaveSchema) LoadV2(bytes);
            else throw new InvalidDataException("Unsupported groundwater save schema.");
        }
        catch (Exception ex) { throw new InvalidDataException("Groundwater state rejected; original data preserved.", ex); }
    }

    private void LoadLegacyV1(byte[] bytes)
    {
        var envelope = JsonSerializer.Deserialize<SaveEnvelopeV1>(bytes, strictJson);
        if (envelope?.Format != "seraph.release.groundwater" || envelope.Schema != 1 || envelope.Entries is null
            || envelope.Entries.Count > MaxLoadedRegions || envelope.Entries.Any(entry => entry is null || entry.State.Validate() is not null))
            throw new InvalidDataException("Unsupported or invalid legacy groundwater state.");
        var seen = new HashSet<RegionKey>();
        foreach (var item in envelope.Entries)
        {
            var key = new RegionKey(item!.X, item.Z, item.Dimension);
            if (!seen.Add(key)) throw new InvalidDataException("Duplicate legacy groundwater region.");
            legacyStates.Add(key, item.State);
        }
    }

    private void LoadV2(byte[] bytes)
    {
        var envelope = JsonSerializer.Deserialize<SaveEnvelopeV2>(bytes, strictJson);
        if (envelope?.Format != "seraph.release.groundwater" || envelope.Schema != SaveSchema || envelope.Entries is null
            || envelope.Entries.Count > MaxLoadedRegions)
            throw new InvalidDataException("Unsupported or invalid groundwater delta state.");
        var seen = new HashSet<RegionKey>();
        foreach (var item in envelope.Entries)
        {
            if (item is null || item.State.HasValue == item.Delta.HasValue)
                throw new InvalidDataException("Groundwater entry must contain exactly one state representation.");
            var key = new RegionKey(item.X, item.Z, item.Dimension);
            if (!seen.Add(key)) throw new InvalidDataException("Duplicate groundwater region.");
            if (item.State is { } state)
            {
                if (state.Validate() is not null) throw new InvalidDataException("Invalid legacy groundwater state.");
                legacyStates.Add(key, state);
            }
            else if (item.Delta is { } delta)
            {
                if (delta.Validate() is not null || !delta.HasChange) throw new InvalidDataException("Invalid groundwater delta.");
                persistedDeltas.Add(key, delta);
            }
        }
    }
}
