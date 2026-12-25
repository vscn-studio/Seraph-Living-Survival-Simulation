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
    private sealed class RoomCache
    {
        internal readonly Dictionary<string, (long Until, double Factor)> Drafts = new();
        internal readonly Dictionary<string, (double CalendarHours, double TemperatureC)> Temperatures = new(StringComparer.Ordinal);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IWorldAccessor, RoomCache> RoomCaches = new();

    internal static double RoomAirTemperature(ICoreServerAPI api, BlockPos pos, double climateTemperatureC,
        SeraphServerConfig config)
    {
        var heat = NearbyHeatSourceStrength(api.World, pos);
        var air = SampleRoom(api, pos, climateTemperatureC, (float)heat, config)?.TemperatureC ?? climateTemperatureC;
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
        var sampledHeat = NearbyHeatSourceStrength(api.World, pos);
        var heat = Math.Clamp(sampledHeat, 0, 10) * config.HeatCacheToRadiantC;
        var rainfall = float.IsFinite(climate.Rainfall) ? Math.Clamp(climate.Rainfall, 0, 1) : 0;
        var room = SampleRoom(api, pos, climate.Temperature, (float)sampledHeat, config);
        var roomAir = room?.TemperatureC;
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
        var roomHeatDelta = Math.Clamp((roomAir ?? climate.Temperature) - climate.Temperature, -100, 100);
        var depth = Math.Max(0, terrainHeight - pos.Y);
        var air = MicroclimateTemperatureModel.UndergroundAir(annualTemperature, roomAir ?? climate.Temperature, depth);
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
        BlockPos? previous = null;
        for (var distance = .5; distance <= 128; distance += .5)
        {
            var pos = new BlockPos((int)Math.Floor(origin.X + sun.X * distance),
                (int)Math.Floor(origin.Y + sun.Y * distance),
                (int)Math.Floor(origin.Z + sun.Z * distance), dimension);
            if (previous is not null && previous.Equals(pos)) continue;
            previous = pos;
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
        var blocks = world.BlockAccessor;
        var strength = 0d;
        for (var dx = -4; dx <= 4; dx++)
        for (var dy = -2; dy <= 2; dy++)
        for (var dz = -4; dz <= 4; dz++)
        {
            var pos = center.AddCopy(dx, dy, dz);
            if (blocks.GetChunkAtBlockPos(pos) is null) continue;
            if (blocks.GetBlockEntity(pos) is not IHeatSource source) continue;
            try
            {
                // Native firepits report source strength independent of the receiver position.
                var distanceSq = pos.DistanceSqToNearerEdge(center.X + .5, center.Y + .9, center.Z + .5);
                var proximity = Math.Min(1, 9 / (8 + Math.Pow(distanceSq, 1.25)));
                var raw = source.GetHeatStrength(world, pos, center);
                if (float.IsFinite(raw) && raw > 0) strength += raw * proximity;
            }
            catch { /* An incompatible third-party heat source is ignored. */ }
            if (strength >= 10) return 10;
        }
        return Math.Clamp(strength, 0, 10);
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

    private static (double TemperatureC, bool Enclosed, double Ventilation)? SampleRoom(ICoreServerAPI api, BlockPos pos,
        double climateTemperatureC, float heatSourceStrength, SeraphServerConfig config)
    {
        try
        {
            var registry = api.ModLoader.GetModSystem<RoomRegistry>();
            var room = registry.GetRoomForPosition(pos);
            if (room?.Location is null) return null;
            var enclosed = room.ExitCount == 0 || room.SkylightCount < room.NonSkylightCount;
            if (!enclosed) return (climateTemperatureC, false, 1);
            var location = room.Location;
            var key = $"{pos.dimension}:{location.X1},{location.Y1},{location.Z1}:{location.X2},{location.Y2},{location.Z2}";
            var volume = Math.Max(1, (double)(location.X2 - location.X1 + 1)
                * (location.Y2 - location.Y1 + 1) * (location.Z2 - location.Z1 + 1));
            var now = api.World.Calendar.TotalHours;
            var cache = RoomCaches.GetValue(api.World, static _ => new RoomCache());
            var ms = api.World.ElapsedMilliseconds;
            if (!cache.Drafts.TryGetValue(key, out var draft) || draft.Until <= ms || draft.Until - ms > 2000)
            {
                if (cache.Drafts.Count >= 1024) cache.Drafts.Clear();
                draft = (ms + 2000, RoomDraft(api.World.BlockAccessor, room, pos, volume));
                cache.Drafts[key] = draft;
            }
            var ventilation = draft.Factor;
            if (!cache.Temperatures.TryGetValue(key, out var previous))
            {
                cache.Temperatures[key] = (now, climateTemperatureC);
                return (climateTemperatureC, true, ventilation);
            }
            var dt = Math.Clamp(now - previous.CalendarHours, 0, 24);
            var inputs = new RoomThermalInputs(climateTemperatureC, float.IsFinite(heatSourceStrength)
                ? Math.Clamp(heatSourceStrength, 0, 10) : 0, true, Math.Max(0, room.CoolingWallCount),
                Math.Max(0, room.NonCoolingWallCount), volume, dt);
            var temperature = RoomTemperatureModel.Advance(previous.TemperatureC, inputs, config.RoomHeatHalfLifeHours,
                config.RoomHeatMaxBonusC, config.RoomHeatCelsiusPerStrength);
            if (!double.IsFinite(temperature)) return null;
            cache.Temperatures[key] = (now, temperature);
            if (cache.Temperatures.Count > 1024) cache.Temperatures.Clear();
            return (Math.Clamp(temperature, -80, 100), true, ventilation);
        }
        catch
        {
            // Room lookup is an optional observation. A missing or incompatible room provider
            // must leave the original climate sample usable.
            return null;
        }
    }
}
