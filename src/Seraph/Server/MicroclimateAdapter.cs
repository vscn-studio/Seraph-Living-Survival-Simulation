using Seraph.Application;
using Seraph.World;
using Seraph.Core.Framework;
using Seraph.Core.State;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed record MicroclimateResult(EnvironmentSample Environment, bool Sheltered, double RawWind, double Rainfall,
    int MappedGarments, double? RoomAirTemperatureC, bool RoomKnown)
{
    // Captured with the environmental values; tooltip rendering must never rescan the world.
    internal PollutionLoad PollutionLoad { get; init; }
    internal double SoilPathogens { get; init; }
    internal double RegionalAirbornePathogens { get; init; }
}

internal static class MicroclimateAdapter
{
    private readonly record struct HeatSource(BlockPos Pos, double Strength);
    private readonly record struct RoomKey(int Dimension, int X1, int Y1, int Z1, int X2, int Y2, int Z2);
    private sealed class RoomCache : Dictionary<RoomKey, RoomState>;
    private sealed class RoomState(byte[] mask, double now)
    {
        internal readonly byte[] Mask = mask;
        internal readonly List<HeatSource> Sources = [];
        internal readonly double Volume = mask.Sum(b => System.Numerics.BitOperations.PopCount((uint)b));
        internal double CalendarHours = now;
        internal double BonusC;
        internal double Strength;
        internal double Ventilation;
        internal long RefreshAt;
        internal int Exits = -1;
    }
    internal readonly record struct RoomClimate(double BonusC, bool Enclosed, double Ventilation, double? RadiantStrength);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IWorldAccessor, RoomCache> RoomCaches = new();

    internal static double RoomAirTemperature(ICoreServerAPI api, BlockPos pos, double climateTemperatureC,
        SeraphServerConfig config)
    {
        var air = climateTemperatureC + (SampleRoom(api, pos, config, false)?.BonusC ?? 0);
        return air - NearbyIceCooling(api.World.BlockAccessor, pos, air);
    }

    public static MicroclimateResult? Sample(ICoreServerAPI api, IServerPlayer player, SeraphServerConfig config)
    {
        var pos = player.Entity.Pos.AsBlockPos;
        var blocks = api.World.BlockAccessor;
        if (blocks.GetChunkAtBlockPos(pos) is null) return null;
        var climate = blocks.GetClimateAt(pos, EnumGetClimateMode.NowValues);
        if (climate is null || !float.IsFinite(climate.Temperature) || climate.Temperature is < -80 or > 80) return null;
        var wind = blocks.GetWindSpeedAt(pos);
        var raw = Math.Sqrt(wind.X * wind.X + wind.Y * wind.Y + wind.Z * wind.Z);
        if (!double.IsFinite(raw)) return null;
        var sheltered = blocks.GetRainMapHeightAt(pos) > pos.Y;
        var inventory = player.InventoryManager.GetOwnInventory(GlobalConstants.characterInvClassName);
        var slots = inventory?.Take(32) ?? [];
        var (clo, mapped) = Clothing(slots, config);
        var headgearShade = HeadgearShade(slots, config);
        var wetness = player.Entity.WatchedAttributes.GetFloat("wetness");
        var wet = float.IsFinite(wetness) ? Math.Clamp(wetness, 0, 1) : 0;
        // Explicit gameplay estimates. Roof is a rain cover proxy, never a certified room or wind measurement.
        clo = Math.Clamp(clo * (1 - 0.4 * wet), 0, 10);
        // The native bodyTemp value is a client-side cache and can remain stale
        // after leaving a heat source. Use the server's current world sample.
        var room = SampleRoom(api, pos, config, true);
        var sampledHeat = room?.RadiantStrength ?? NearbyHeatSourceStrength(api.World, pos);
        var heat = Math.Clamp(sampledHeat, 0, 10) * config.HeatCacheToRadiantC;
        var rainfall = float.IsFinite(climate.Rainfall) ? Math.Clamp(climate.Rainfall, 0, 1) : 0;
        var roomHeatDelta = room?.BonusC ?? 0;
        var enclosed = room?.Enclosed == true;
        if (enclosed) sheltered = true;
        var terrainHeight = 0;
        var annualTemperature = climate.Temperature;
        try
        {
            terrainHeight = blocks.GetTerrainMapheightAt(pos);
            var annualClimate = blocks.GetClimateAt(pos, EnumGetClimateMode.WorldGenValues);
            if (annualClimate is not null && float.IsFinite(annualClimate.Temperature))
                annualTemperature = annualClimate.Temperature;
        }
        catch { /* Terrain and worldgen climate are unavailable in some dimensions. */ }
        var depth = Math.Max(0, terrainHeight - pos.Y);
        var air = MicroclimateTemperatureModel.UndergroundAir(annualTemperature, climate.Temperature, depth, roomHeatDelta);
        double? roomAir = room is null ? null : air;
        var ventilation = room?.Ventilation ?? 1;
        var ice = NearbyIceCooling(blocks, pos, air);
        air -= ice;
        var load = Seraph.World.WaterQuality.PollutionAt(api.World, pos);
        var pollution = PollutionModel.Levels(load);
        var regional = Seraph.World.WaterQuality.RegionAt(api.World, pos);
        var accumulation = (enclosed ? 1.7 : 1) / (1 + raw * .2);
        var environmentalContamination = Math.Max(PollutionModel.Levels(load with { Chemical = 0 }).Water, regional.SoilPathogens);
        var diseaseSources = Seraph.World.WaterQuality.DiseaseSourcesAt(api.World, pos).ToDictionary(p => p.Key, p => p.Value);
        foreach (var source in Seraph.World.WaterQuality.ConfiguredRespiratorySourcesAt(api.World, pos, config))
            diseaseSources[source.Key] = Math.Min(100, diseaseSources.GetValueOrDefault(source.Key) + source.Value);
        var shoes = inventory?.Take(32).OfType<ItemSlotCharacter>().FirstOrDefault(s => s.Type == EnumCharacterDressType.Foot)?.Itemstack;
        var footwear = shoes is null ? 0 : shoes.Collectible.GetMaxDurability(shoes) is var maximum && maximum > 0
            ? Math.Clamp(shoes.Collectible.GetRemainingDurability(shoes) / (double)maximum, 0, 1) : 1;
        if (diseaseSources.ContainsKey("tetanus")) diseaseSources["tetanus"] *= 1 - footwear;
        var waterContact = WaterImmersion.Sample(blocks, player.Entity);
        var immersion = waterContact.Source is { } waterPos
            ? Seraph.World.WaterQuality.WorldSource(api.World, waterPos, config) : null;
        var submerged = immersion is null ? 0 : waterContact.Fraction;
        if (immersion is { } water)
            foreach (var agent in water.PathogensPerL.Where(p => Pathogens.Wound(p.Key)))
                diseaseSources[agent.Key] = Math.Max(diseaseSources.GetValueOrDefault(agent.Key), agent.Value);
        // Ordinary roofs, hides and smoke do not establish a named infectious source.
        // Five local loaded-block reads, on the server thread; no world scan from tooltips.
        var vegetation = !sheltered && !player.Entity.Swimming && air is >= 12 and <= 35
            && new[] { pos, pos.AddCopy(1, 0, 0), pos.AddCopy(-1, 0, 0), pos.AddCopy(0, 0, 1), pos.AddCopy(0, 0, -1) }
                .Any(p => blocks.GetChunkAtBlockPos(p) is not null
                    && blocks.GetBlock(p).BlockMaterial is EnumBlockMaterial.Plant or EnumBlockMaterial.Leaves);
        var humidity = HumidityModel.RelativeHumidity(climate.WorldgenRainfall, climate.Rainfall, annualTemperature, air);
        if (!double.IsFinite(humidity)) humidity = config.DefaultRelativeHumidity;
        var daylight = 0d;
        var sun = new Vec3f();
        // Native daylight brightness includes moonlight. Direct solar heat follows solar elevation.
        try
        {
            sun = api.World.Calendar.GetSunPosition(player.Entity.Pos.XYZ, api.World.Calendar.TotalDays);
            daylight = Math.Clamp(sun.Y, 0, 1);
        }
        catch { /* Calendar lighting is optional on partially initialized worlds. */ }
        var solarOrigin = player.Entity.Pos.XYZ.AddCopy(0, 1, 0);
        var solarVisibility = SolarVisibility(blocks, solarOrigin, player.Entity.Pos.Dimension, sun);
        var solarExposure = SolarExposure(solarVisibility, headgearShade);
        var solar = config.SolarPowerWAtFullExposure * daylight * solarExposure;
        var radiant = MicroclimateTemperatureModel.Radiant(air, annualTemperature, solarVisibility,
            shoes is not null, heat);
        var environment = new EnvironmentSample
        {
            IceCoolingC = ice,
            AirTemperatureC = Math.Clamp(air, -80, 100),
            RadiantTemperatureC = Math.Clamp(radiant, -80, 100),
            AbsorbedSolarPowerW = Math.Clamp(solar, 0, 10000),
            RelativeHumidity = humidity,
            WindSpeedMps = Math.Clamp(raw * config.WindGameUnitToMps * (sheltered ? .1 + .6 * ventilation : 1), 0, 100),
            ClothingInsulationClo = clo, ClothingEvaporativeResistanceM2PaPerW = Math.Max(1, 25 * clo),
            WaterImmersionFraction = submerged,
            ContactConductanceWPerK = WaterImmersion.Conductance(submerged, clo),
            ContactTemperatureC = immersion is null ? air : Math.Clamp(immersion.TemperatureC, -80, 100),
            RainFilmInflowKgPerSecond = sheltered || climate.Temperature < 0 ? 0 : rainfall * config.RainGameUnitToFilmKgPerSecond,
            AirPollution = Math.Clamp(Math.Max(pollution.Smoke, regional.Air.Total) * accumulation, 0, 1),
            AirbornePathogens = Math.Clamp(Math.Max(pollution.BiologicalAir, regional.AirbornePathogens) * accumulation, 0, 1),
            CarbonMonoxide = Math.Clamp(regional.Air.CO * accumulation, 0, 1),
            ToxicGas = Math.Clamp(regional.Air.Toxicity * accumulation, 0, 1),
            EnvironmentalContamination = environmentalContamination,
            RoomHeatDeltaC = roomHeatDelta,
            RoomVentilation = ventilation,
            DiseaseSources = diseaseSources,
            ColdExposureByRegion = RegionalColdExposure(inventory?.Take(32) ?? []),
            VectorSuitable = vegetation,
            WashedByEnvironment = player.Entity.Swimming || !sheltered && rainfall > .1 && climate.Temperature > 0,
            DampSkin = wet > .5,
            SourceQuality = EnvironmentSourceQuality.AllEstimated
        };
        return environment.Validate() is null ? new(environment, sheltered, raw, rainfall, mapped, roomAir, room is not null) {
            PollutionLoad = load, SoilPathogens = regional.SoilPathogens, RegionalAirbornePathogens = regional.AirbornePathogens
        } : null;
    }

    /// <summary>Returns daylight reaching skin after local cover and headgear.</summary>
    internal static double SolarExposure(double visibility, double headgearShade)
    {
        return Math.Clamp(visibility, 0, 1) * (1 - Math.Clamp(headgearShade, 0, 1));
    }

    internal static double SolarVisibility(IBlockAccessor blocks, Vec3d origin, int dimension, Vec3f sun)
    {
        if (sun.Y <= 0) return 0;
        var visible = 1d;
        var pos = new BlockPos(dimension);
        for (var distance = .5; distance <= 128; distance += .5)
        {
            var x = (int)Math.Floor(origin.X + sun.X * distance);
            var y = (int)Math.Floor(origin.Y + sun.Y * distance);
            var z = (int)Math.Floor(origin.Z + sun.Z * distance);
            if (distance > .5 && pos.X == x && pos.Y == y && pos.Z == z) continue;
            pos.Set(x, y, z);
            if (blocks.GetChunkAtBlockPos(pos) is null)
                return Math.Min(visible, SkyLightVisibility(blocks, origin, dimension));
            var block = blocks.GetBlock(pos);
            var absorption = Math.Clamp(block.GetLightAbsorption(blocks, pos), 0, 15) / 15d;
            visible *= 1 - absorption;
            if (visible < .02) return 0;
        }
        return Math.Min(visible, SkyLightVisibility(blocks, origin, dimension));
    }

    private static double SkyLightVisibility(IBlockAccessor blocks, Vec3d origin, int dimension)
    {
        var pos = new BlockPos((int)Math.Floor(origin.X), (int)Math.Floor(origin.Y),
            (int)Math.Floor(origin.Z), dimension);
        if (blocks.GetChunkAtBlockPos(pos) is null) return 0;
        // Skylight propagates around corners, so heavily reduced values indicate cover.
        return Math.Clamp((blocks.GetLightLevel(pos, EnumLightLevelType.OnlySunLight) - 8) / 23d, 0, 1);
    }

    internal static (double Clo, int Mapped) Clothing(IEnumerable<ItemSlot> slots, SeraphServerConfig config)
    {
        var clo = 0d;
        var mapped = 0;
        var unknownGarment = false;
        foreach (var slot in slots.Take(32))
        {
            try
            {
                if (slot is ItemSlotCharacter { Type: EnumCharacterDressType.ArmorHead or EnumCharacterDressType.ArmorBody or EnumCharacterDressType.ArmorLegs }) continue;
                var stack = slot?.Itemstack;
                if (stack?.Collectible?.Code is not { } code) continue;
                if (config.ClothingCloByCode.TryGetValue(code.ToString(), out var layer))
                { clo += layer; mapped++; continue; }
                if (Api.ApiData.Clothing.TryGetValue(stack.Collectible, out var registered))
                { clo += registered.InsulationClo; mapped++; continue; }
                var attributes = stack.ItemAttributes;
                var category = attributes?["clothescategory"].AsString();
                if (Enum.TryParse<EnumCharacterDressType>(category, true, out var dress)
                    && dress is EnumCharacterDressType.ArmorHead or EnumCharacterDressType.ArmorBody or EnumCharacterDressType.ArmorLegs) continue;
                if (attributes?["warmth"].Exists == true)
                {
                    var warmth = attributes["warmth"].AsDouble(double.NaN);
                    var condition = stack.Attributes.GetFloat("condition", 1);
                    if (double.IsFinite(warmth) && warmth >= 0 && float.IsFinite(condition))
                    {
                        // Same condition curve as native wearable warmth, without initializing or wearing the item.
                        clo += .1 * Math.Min(warmth, Math.Clamp(condition, 0, 1) * 2 * warmth);
                        mapped++;
                        continue;
                    }
                }
                if (!string.IsNullOrWhiteSpace(category)) unknownGarment = true;
            }
            catch { /* A third-party slot must not invalidate the remaining clothing sample. */ }
        }
        // One fallback allowance for unknown garments, never for an empty/naked character.
        if (unknownGarment) clo += config.DefaultClothingClo;
        return (Math.Clamp(clo, 0, 10), mapped);
    }

    internal static double HeadgearShade(IEnumerable<ItemSlot> slots, SeraphServerConfig config)
    {
        var shade = 0d;
        foreach (var slot in slots.Take(32))
        {
            try
            {
                var character = slot as ItemSlotCharacter;
                var stack = slot?.Itemstack;
                if (stack?.Collectible?.Code is not { } code || !IsHeadgear(character, stack)) continue;
                double? value = config.HeadgearShadeByCode.TryGetValue(code.ToString(), out var mapped)
                    ? mapped : Api.ApiData.Clothing.TryGetValue(stack.Collectible, out var registered) ? registered.SunShade : AttributeShade(stack);
                if (value is null && (character?.Type == EnumCharacterDressType.Head
                    || stack.ItemAttributes?["clothescategory"].AsString()?.Equals("Head", StringComparison.OrdinalIgnoreCase) == true))
                    value = config.HeadgearDefaultShadeFraction;
                if (value is { } amount && double.IsFinite(amount)) shade = Math.Max(shade, Math.Clamp(amount, 0, 1));
            }
            catch { /* A third-party head slot must not invalidate climate sampling. */ }
        }
        return shade;
    }

    private static bool IsHeadgear(ItemSlotCharacter? character, ItemStack stack)
    {
        if (character?.Type is EnumCharacterDressType.Head or EnumCharacterDressType.Face or EnumCharacterDressType.ArmorHead)
            return true;
        var category = stack.ItemAttributes?["clothescategory"].AsString();
        return Enum.TryParse<EnumCharacterDressType>(category, true, out var dress)
            && dress is EnumCharacterDressType.Head or EnumCharacterDressType.Face or EnumCharacterDressType.ArmorHead;
    }

    private static double? AttributeShade(ItemStack stack)
    {
        var attributes = stack.ItemAttributes;
        foreach (var key in new[] { "shade", "sunshade", "sunShade" })
        {
            if (attributes?[key].Exists != true) continue;
            var value = attributes[key].AsDouble(double.NaN);
            if (double.IsFinite(value)) return value;
        }
        return null;
    }

    private static IReadOnlyDictionary<string, double> RegionalColdExposure(IEnumerable<ItemSlot> slots)
    {
        var covered = new HashSet<EnumCharacterDressType>();
        foreach (var slot in slots.Take(32).OfType<ItemSlotCharacter>())
        {
            if (slot.Itemstack is null) continue;
            covered.Add(slot.Type);
        }
        bool Has(params EnumCharacterDressType[] types) => types.Any(covered.Contains);
        var head = Has(EnumCharacterDressType.Head, EnumCharacterDressType.ArmorHead, EnumCharacterDressType.Face,
            EnumCharacterDressType.Neck);
        var upper = Has(EnumCharacterDressType.UpperBody, EnumCharacterDressType.UpperBodyOver,
            EnumCharacterDressType.ArmorBody, EnumCharacterDressType.Shoulder);
        var arms = Has(EnumCharacterDressType.Arm, EnumCharacterDressType.Hand, EnumCharacterDressType.UpperBody,
            EnumCharacterDressType.UpperBodyOver, EnumCharacterDressType.ArmorBody, EnumCharacterDressType.Shoulder);
        var legs = Has(EnumCharacterDressType.LowerBody, EnumCharacterDressType.ArmorLegs);
        var feet = Has(EnumCharacterDressType.Foot);
        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["head-neck"] = head ? 0 : 1,
            ["chest"] = upper ? 0 : 1,
            ["abdomen"] = upper ? 0 : 1,
            ["left-arm"] = arms ? 0 : 1, ["right-arm"] = arms ? 0 : 1,
            ["left-leg"] = legs ? 0 : 1, ["right-leg"] = legs ? 0 : 1,
            ["left-foot"] = feet ? 0 : 1, ["right-foot"] = feet ? 0 : 1
        };
    }

    private static double NearbyHeatSourceStrength(IWorldAccessor world, BlockPos center)
    {
        // Outdoor radiation is local. WalkBlocks visits loaded chunks only, including both
        // fluid and solid layers, without a per-cell chunk or block-entity lookup for air.
        var strength = 0d;
        var pos = center.Copy();
        world.BlockAccessor.WalkBlocks(center.AddCopy(-6, -3, -6), center.AddCopy(6, 3, 6), (block, x, y, z) =>
        {
            if (strength >= 10 || block.Id == 0) return;
            pos.Set(x, y, z);
            var raw = HeatAt(world, block, pos, center);
            if (raw > 0) strength += Radiation(world.BlockAccessor, center, pos, raw, false);
        });
        return Math.Min(10, strength);
    }

    private static double HeatAt(IWorldAccessor world, Block block, BlockPos pos, BlockPos receiver)
    {
        try
        {
            // As in vanilla, query one provider per block. A HeatSource behavior may
            // itself delegate to the block entity (including stone-upgraded firepits).
            var source = block.GetInterface<IHeatSource>(world, block.EntityClass is null ? null : pos);
            if (source is null) return 0;
            var raw = source.GetHeatStrength(world, pos.Copy(), receiver.Copy());
            return float.IsFinite(raw) && raw > 0 ? raw : 0;
        }
        catch { return 0; } // A third-party heater cannot invalidate the other sources.
    }

    private static double Radiation(IBlockAccessor blocks, BlockPos center, BlockPos pos, double raw, bool indoors)
    {
        var distanceSq = pos.DistanceSqToNearerEdge(center.X + .5, center.Y + .9, center.Z + .5);
        if (distanceSq > 1 && !ScentCoordinator.ClearPath(blocks,
            new Vec3d(pos.X + .5, pos.InternalY + .5, pos.Z + .5),
            new Vec3d(center.X + .5, center.InternalY + .9, center.Z + .5))) return 0;
        return raw * Math.Min(1, 9 / (8 + Math.Pow(distanceSq, indoors ? .875 : 1.25)));
    }

    // Six short rays through loaded air. Solid walls stop cooling and unrelated chunks stay unloaded.
    internal static double NearbyIceCooling(IBlockAccessor blocks, BlockPos center, double air)
    {
        if (air <= 0) return 0;
        var cooling = 0d;
        foreach (var direction in BlockFacing.ALLFACES)
        {
            var pos = center.Copy();
            for (var step = 1; step <= 3; step++)
            {
                pos.Add(direction);
                if (blocks.GetChunkAtBlockPos(pos) is null) break;
                var block = blocks.GetBlock(pos);
                if (block.BlockMaterial == EnumBlockMaterial.Ice)
                {
                    cooling += 2.5 / step;
                    if (cooling >= 5) return Math.Min(air, 5);
                    break;
                }
                if (block.Id != 0 && block.SideSolid[direction.Opposite.Index]) break;
            }
        }
        return Math.Min(air, cooling);
    }

    internal static double DraftFactor(int exits, double volume, double flue)
    {
        var opening = Math.Max(0, exits) * .32;
        var exchange = (opening + flue) * Math.Clamp(Math.Sqrt(64 / Math.Max(1, volume)), .5, 1.25);
        return 1 - .96 * Math.Exp(-exchange);
    }

    private static double RoomDraft(IBlockAccessor blocks, Room room, BlockPos pos, double volume)
    {
        var box = room.Location;
        var flow = 0d;
        // Use loaded block entities, including the ceiling just outside the room mask.
        for (var x = box.X1 >> 5; x <= box.X2 >> 5; x++)
        for (var y = box.Y1 >> 5; y <= (box.Y2 + 1) >> 5; y++)
        for (var z = box.Z1 >> 5; z <= box.Z2 >> 5; z++)
        {
            var chunk = blocks.GetChunkAtBlockPos(new BlockPos(x << 5, y << 5, z << 5, pos.dimension));
            if (chunk?.BlockEntities == null) continue;
            foreach (var be in chunk.BlockEntities.Values)
            {
                if (be is not BlockEntityChimney || be.Pos.dimension != pos.dimension) continue;
                var intake = be.Pos.DownCopy();
                var outlet = be.Pos.UpCopy(2);
                if (!room.Contains(intake) || !ChimneyGeometry.Opening(blocks.GetBlock(intake), BlockFacing.UP)
                    || !ChimneyGeometry.Opening(blocks.GetBlock(be.Pos.UpCopy()), BlockFacing.DOWN)
                    || !ChimneyGeometry.Opening(blocks.GetBlock(outlet), BlockFacing.DOWN)
                    || blocks.GetRainMapHeightAt(outlet) > outlet.Y) continue;
                var wind = blocks.GetWindSpeedAt(outlet);
                var speed = Math.Sqrt(wind.X * wind.X + wind.Z * wind.Z);
                flow += .75 + .1 * Math.Clamp(be.Pos.Y - box.Y1, 1, 8) + .45 * Math.Clamp(speed, 0, 1);
            }
        }
        return DraftFactor(room.ExitCount, volume, flow);
    }

    private static RoomClimate? SampleRoom(ICoreServerAPI api, BlockPos pos, SeraphServerConfig config, bool radiation)
    {
        try
        {
            var room = api.ModLoader.GetModSystem<RoomRegistry>()?.GetRoomForPosition(pos);
            if (room?.Location is null) return null;
            return ObserveRoom(api.World, room, pos, config, radiation);
        }
        catch
        {
            // A missing room provider must leave the original climate and local heat usable.
            return null;
        }
    }

    internal static RoomClimate ObserveRoom(IWorldAccessor world, Room room, BlockPos pos,
        SeraphServerConfig config, bool radiation)
    {
        var enclosed = room.ExitCount == 0 || room.SkylightCount < room.NonSkylightCount;
        if (!enclosed || room.AnyChunkUnloaded != 0) return new(0, false, 1, null);
        var box = room.Location;
        var key = new RoomKey(pos.dimension, box.X1, box.Y1, box.Z1, box.X2, box.Y2, box.Z2);
        var cache = RoomCaches.GetValue(world, static _ => new RoomCache());
        var now = world.Calendar.TotalHours;
        if (!cache.TryGetValue(key, out var state) || !room.PosInRoom.AsSpan().SequenceEqual(state.Mask)
            || now < state.CalendarHours)
        {
            if (cache.Count >= 1024) cache.Clear();
            cache[key] = state = new RoomState(room.PosInRoom, now);
        }
        var ms = world.ElapsedMilliseconds;
        if (state.Exits != room.ExitCount || state.RefreshAt <= ms || state.RefreshAt - ms > 2000)
        {
            state.Ventilation = RoomDraft(world.BlockAccessor, room, pos, state.Volume);
            state.Sources.Clear();
            if (room.ExitCount == 0)
            {
                var cursor = pos.Copy();
                world.BlockAccessor.WalkBlocks(new BlockPos(box.X1, box.Y1, box.Z1, pos.dimension),
                    new BlockPos(box.X2, box.Y2, box.Z2, pos.dimension), (block, x, y, z) =>
                {
                    if (block.Id == 0) return;
                    cursor.Set(x, y, z);
                    if (!room.Contains(cursor)) return;
                    // Evaluate at the source, so neither a distant player nor a bath can
                    // reduce the energy supplied to a shared room.
                    var raw = HeatAt(world, block, cursor, cursor);
                    if (raw > 0) state.Sources.Add(new(cursor.Copy(), raw));
                });
            }
            state.Exits = room.ExitCount;
            state.RefreshAt = ms + 2000;
        }
        // A roof still shelters the player but an open volume cannot store room heat.
        if (room.ExitCount != 0)
        {
            state.Strength = state.BonusC = 0;
            state.CalendarHours = now;
            return new(0, true, state.Ventilation, null);
        }

        var strength = 0d;
        var direct = 0d;
        foreach (var source in state.Sources)
        {
            strength += source.Strength;
            if (radiation && direct < 10)
                direct += Radiation(world.BlockAccessor, pos, source.Pos, source.Strength, true);
        }
        // Only store the excess over local climate. A newly observed fire cannot heat
        // the room retroactively over a long absence. Each calendar interval settles once.
        var dt = Math.Clamp(now - state.CalendarHours, 0, 24);
        if (dt > 0)
        {
            var inputs = new RoomThermalInputs(0, Math.Min(state.Strength, strength), true,
                Math.Max(0, room.CoolingWallCount), Math.Max(0, room.NonCoolingWallCount), state.Volume, dt, state.Ventilation);
            state.BonusC = RoomTemperatureModel.Advance(state.BonusC, inputs, config.RoomHeatHalfLifeHours,
                config.RoomHeatMaxBonusC, config.RoomHeatCelsiusPerStrength);
        }
        state.CalendarHours = now;
        state.Strength = strength;
        return new(state.BonusC, true, state.Ventilation, Math.Min(10, direct));
    }
}
