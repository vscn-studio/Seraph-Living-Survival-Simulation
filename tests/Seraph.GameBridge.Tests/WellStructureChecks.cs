using System.Reflection;
using Vintagestory.API.Datastructures;
using System.Text.Json;
using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

internal static class WellStructureChecks
{
    internal static void Run(string root, string gamePath)
    {
        var head = new Block { Code = new("vsslssmod:wellhead"), BlockId = 1 };
        var wall = new Block { Code = new("vsslssmod:wellwall"), BlockId = 2 };
        var support = new Block { Code = new("game:rock-granite"), BlockId = 3,
            MatterState = EnumMatterState.Solid, SideSolid = new SmallBoolArray(63) };
        var air = new Block { Code = new("game:air"), BlockId = 0 };
        Block foundation = support;
        var accessor = (IBlockAccessor)RoutingProxy.Make(typeof(IBlockAccessor), (method, args) =>
        {
            if (method.Name != "GetBlock") throw new Exception("Unexpected well call " + method.Name);
            var p = (BlockPos)args![0]!;
            return p.Y == 20 ? head : p.Y is 18 or 19 ? wall : p.Y == 17 ? foundation : air;
        });
        var pos = new BlockPos(10, 20, 10, 0);
        var resolver = typeof(BlockBathtub).Assembly.GetType("Seraph.World.WellStructureResolver", true)!;
        bool Resolve(string method, BlockPos target) => (bool)resolver.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [accessor, target, null])!;
        Require(Resolve("TryFromHead", pos),
            "Supported well rejected.");
        foreach (var missing in new[] { air, new Block { BlockId = 4, MatterState = EnumMatterState.Liquid },
            new Block { BlockId = 5, MatterState = EnumMatterState.Solid, SideSolid = new SmallBoolArray(0) } })
        {
            foundation = missing;
            Require(!Resolve("TryFromHead", pos)
                && !Resolve("TryFromWall", pos.AddCopy(0, -1, 0)),
                "Well remained usable without a solid foundation.");
        }
        foundation = support;
        Require(Resolve("TryFromWall", pos.AddCopy(0, -1, 0)), "Restored foundation ignored.");
        head.Code = new("vsslssmod:pumpbase");
        Require(Resolve("TryFromHead", pos) && Resolve("TryFromWall", pos.DownCopy()), "Pump shaft did not resolve from both ends.");
        head.Code = new("vsslssmod:wellhead");
        var strata = support;
        var loaded = true;
        var terrain = 12;
        var strataLayers = 2;
        var loadedChunk = (IWorldChunk)RoutingProxy.Make(typeof(IWorldChunk), (_, _) => throw new Exception("Protection must not scan chunks."));
        var strataAccessor = (IBlockAccessor)RoutingProxy.Make(typeof(IBlockAccessor), (method, args) => method.Name switch {
            "GetTerrainMapheightAt" => terrain,
            "GetChunkAtBlockPos" => loaded ? loadedChunk : null,
            "GetBlock" => ((BlockPos)args![0]!).Y < strataLayers ? strata : air,
            _ => throw new Exception("Unexpected protected-intake call " + method.Name)
        });
        var protectedBounds = new WellStructureResolver.Bounds(pos, 0, 19, 20);
        Require(WellStructureResolver.ProtectedIntake(strataAccessor, protectedBounds), "Deep isolated natural intake was not protected.");
        terrain = 11;
        Require(!WellStructureResolver.ProtectedIntake(strataAccessor, protectedBounds), "A shallow well received deep protection.");
        terrain = 12; strataLayers = 1;
        Require(!WellStructureResolver.ProtectedIntake(strataAccessor, protectedBounds), "One rock layer counted as two.");
        strataLayers = 2; strata = new Block { Code = new("game:stonebricks-granite"), BlockId = 9 };
        Require(!WellStructureResolver.ProtectedIntake(strataAccessor, protectedBounds), "Built masonry counted as natural isolation.");
        strata = support; loaded = false;
        Require(!WellStructureResolver.ProtectedIntake(strataAccessor, protectedBounds), "Unloaded geology granted protection.");
        using var block = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "assets/vsslssmod/blocktypes/wellwall.json")));
        Require(!block.RootElement.TryGetProperty("collisionBoxes", out _)
            && !block.RootElement.TryGetProperty("selectionBoxes", out _), "Well wall retained hollow collision overrides.");
        Require(wall.GetCollisionBoxes(accessor, pos.AddCopy(0, -1, 0)).Any(b => b.X1 <= .5 && b.X2 >= .5 && b.Z1 <= .5 && b.Z2 >= .5),
            "Native well wall collision does not cover its center.");
        JsonElement ReadAsset(string relative)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, relative)));
            return document.RootElement.Clone();
        }
        (float Min, float Max) VerticalBounds(string relative)
        {
            var elements = ReadAsset(relative).GetProperty("elements").EnumerateArray();
            var min = float.MaxValue; var max = float.MinValue;
            foreach (var element in elements)
            {
                min = Math.Min(min, element.GetProperty("from")[1].GetSingle());
                max = Math.Max(max, element.GetProperty("to")[1].GetSingle());
            }
            return (min, max);
        }
        Require(VerticalBounds("assets/vsslssmod/shapes/block/latrine.json") == (0, 2),
            "Latrine render geometry no longer matches the two-voxel blueprint height.");
        Require(VerticalBounds("assets/vsslssmod/shapes/block/wellhead.json") == (0, 27),
            "Wellhead geometry was not restored to the two-cell blueprint scale.");
        var wellheadShape = ReadAsset("assets/vsslssmod/shapes/block/wellhead.json");
        Require(!wellheadShape.GetProperty("elements").EnumerateArray()
                .Any(e => e.GetProperty("name").GetString()!.StartsWith("rope-coil-", StringComparison.Ordinal)),
            "Wellhead retained the decorative rope coils around its wooden spindle.");
        foreach (var model in new[] { "latrine", "wellhead" })
        {
            foreach (var element in ReadAsset($"assets/vsslssmod/shapes/block/{model}.json").GetProperty("elements").EnumerateArray())
            {
                foreach (var face in element.GetProperty("faces").EnumerateObject())
                {
                    Require(face.Value.GetProperty("uv").ValueKind == JsonValueKind.Array
                        && face.Value.GetProperty("uv").GetArrayLength() == 4,
                        $"{model} {element.GetProperty("name").GetString()} {face.Name} lost BuildWright's exported UV.");
                    if (face.Value.GetProperty("texture").GetString() == "#woodud")
                        Require(face.Value.TryGetProperty("rotation", out var rotation) && rotation.GetInt32() == 90,
                            $"{model} {element.GetProperty("name").GetString()} {face.Name} lost BuildWright's UV rotation.");
                }
            }
        }
        foreach (var item in new[] { "soap", "soap-powder", "ash", "seasalt" })
        {
            var itemJson = ReadAsset("assets/vsslssmod/itemtypes/" + item + ".json");
            var behavior = itemJson.GetProperty("behaviors").EnumerateArray()
                .Single(value => value.GetProperty("name").GetString() == "GroundStorable");
            Require(behavior.GetProperty("properties").GetProperty("collisionBox").GetProperty("y2").GetSingle() == .125f,
                item + " does not use the vanilla low-profile ground-storage collision.");
            var expectedGuiScale = item == "soap" ? 4.9f : 2.54f;
            Require(itemJson.GetProperty("guiTransform").GetProperty("scale").GetSingle() == expectedGuiScale
                && itemJson.GetProperty("groundTransform").GetProperty("scale").GetSingle() == 4.5f,
                item + " does not use the vanilla bread/potash preview scale.");
        }
        var salt = ReadAsset("assets/vsslssmod/itemtypes/seasalt.json");
        Require(salt.GetProperty("shape").GetProperty("base").GetString() == "game:item/resource/crushed/normal"
            && salt.GetProperty("textures").GetProperty("quartz").GetProperty("base").GetString() == "vsslssmod:item/seasalt"
            && File.Exists(Path.Combine(root, "assets/vsslssmod/textures/item/seasalt.png"))
            && salt.GetProperty("maxstacksize").GetInt32() == 64
            && salt.GetProperty("creativeinventory").GetProperty("vsslssmod")[0].GetString() == "*"
            && salt.GetProperty("behaviors")[0].GetProperty("properties").GetProperty("layout").GetString() == "Messy12"
            && salt.GetProperty("attributes").GetProperty("dissolveInWater").GetBoolean(),
            "Sea salt lost native shape texture slot, mod tab, stack size or vanilla ground-storage behavior.");
        Require(ReadAsset("assets/game/lang/zh-cn.json").GetProperty("tabname-vsslssmod").GetString() == "炽天使：生存模拟",
            "Creative tab does not use the full mod name.");
        var ash = ReadAsset("assets/vsslssmod/itemtypes/ash.json");
        Require(ash.GetProperty("texture").GetProperty("base").GetString() == "vsslssmod:item/ash"
            && ash.GetProperty("attributes").GetProperty("inContainerTexture").GetProperty("base").GetString() == "vsslssmod:item/ash"
            && ash.GetProperty("attributes").GetProperty("fertilizerProps").GetProperty("p").GetInt32() == 4
            && ash.GetProperty("attributes").GetProperty("fertilizerProps").GetProperty("k").GetInt32() == 22
            && ash.GetProperty("attributes").GetProperty("dissolveInWater").GetBoolean()
            && File.Exists(Path.Combine(root, "assets/vsslssmod/textures/item/ash.png")),
            "Ash texture, fertilizer value, or water solubility is incorrect.");
        var lye = ReadAsset("assets/vsslssmod/itemtypes/lye.json");
        Require(lye.GetProperty("class").GetString() == "ItemLiquidPortion"
            && lye.GetProperty("texture").GetProperty("base").GetString() == "vsslssmod:block/liquid/lye"
            && lye.GetProperty("attributes").GetProperty("waterTightContainerProps").GetProperty("texture").GetProperty("base").GetString()
                == "vsslssmod:block/liquid/lye"
            && File.Exists(Path.Combine(root, "assets/vsslssmod/textures/block/liquid/lye.png")),
            "Lye is not a pale-yellow liquid portion.");
        var lyeRecipe = ReadAsset("assets/vsslssmod/recipes/barrel/lye.json");
        Require(lyeRecipe.GetProperty("sealHours").GetInt32() == 24
            && lyeRecipe.GetProperty("ingredients")[0].GetProperty("quantity").GetInt32() == 3
            && lyeRecipe.GetProperty("ingredients")[1].GetProperty("litres").GetInt32() == 5
            && lyeRecipe.GetProperty("output").GetProperty("litres").GetInt32() == 5,
            "Ash lye barrel recipe has an incorrect three-ash, five-litre, 24-hour process.");
        var soapRecipes = ReadAsset("assets/vsslssmod/recipes/barrel/soap.json").EnumerateArray().ToArray();
        Require(soapRecipes.Length == 2 && soapRecipes.All(r => r.GetProperty("sealHours").GetInt32() == 12)
            && soapRecipes.All(r => r.GetProperty("ingredients").GetArrayLength() == 2
                && r.GetProperty("output").GetProperty("code").GetString() == "vsslssmod:soap")
            && soapRecipes.All(r => r.GetProperty("ingredients").EnumerateArray().Any(i => i.GetProperty("code").GetString() == "vsslssmod:lye"
                && i.GetProperty("litres").GetDouble() == .5)),
            "Plain soaps use an incorrect sealed lye process or a herbal soap recipe remains.");
        Require(ReadAsset("assets/vsslssmod/itemtypes/soap-powder.json").GetProperty("texture").GetProperty("base").GetString()
                == "vsslssmod:item/soap",
            "Soap powder does not use the mottled teal soap material.");
        var chimney = ReadAsset("assets/vsslssmod/blocktypes/chimney.json");
        var chimneyShape = ReadAsset("assets/vsslssmod/shapes/block/chimney.json");
        Require(chimney.GetProperty("shape").GetProperty("base").GetString() == "vsslssmod:block/chimney"
            && VerticalBounds("assets/vsslssmod/shapes/block/chimney.json") == (-3, 32)
            && chimney.GetProperty("selectionBoxes")[0].GetProperty("y1").GetSingle() == -3f/16
            && chimney.GetProperty("selectionBoxes")[0].GetProperty("y2").GetSingle() == 2
            && chimney.GetProperty("collisionBoxes").GetArrayLength() > 3,
            "Chimney bounds no longer match its grille, embedded middle and upper model.");
        foreach (var element in chimneyShape.GetProperty("elements").EnumerateArray())
        {
            var from = element.GetProperty("from"); var to = element.GetProperty("to");
            var uv = element.GetProperty("faces").GetProperty("south").GetProperty("uv");
            Require(Math.Abs(uv[2].GetSingle() - uv[0].GetSingle()) == to[0].GetSingle() - from[0].GetSingle()
                && Math.Abs(uv[3].GetSingle() - uv[1].GetSingle()) == to[1].GetSingle() - from[1].GetSingle(),
                "Chimney chisel faces stretch the whole texture instead of retaining voxel texel density.");
        }
        var soap = ReadAsset("assets/vsslssmod/itemtypes/soap.json");
        Require(soap.GetProperty("shape").GetProperty("base").GetString() == "game:item/food/bread/speltbread"
            && soap.GetProperty("textures").GetProperty("bread").GetProperty("base").GetString() == "vsslssmod:item/soap",
            "Soap no longer uses the vanilla bread geometry with its custom texture.");
        foreach (var item in new[] { "soap-chamomile", "soap-lavender", "soap-mint", "soap-sage", "soap-thyme" })
        {
            Require(!File.Exists(Path.Combine(root, "assets/vsslssmod/itemtypes/" + item + ".json")),
                item + " still has an item definition after herbal soap removal.");
        }
        using (var language = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "assets/vsslssmod/lang/zh-cn.json"))))
            Require(language.RootElement.GetProperty("item-soap").GetString() == "肥皂", "Base soap display name retained the shape description.");
        Console.WriteLine("PASS fixture blueprint model bounds and vanilla ground-storage item behavior");
        var tree = new TreeAttribute();
        tree.SetDouble("storageL", 600000); tree.SetDouble("capacityL", 900000); tree.SetFloat("fillFraction", .7f);
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (method, _) =>
            method.Name == "get_Side" ? EnumAppSide.Server
                : throw new Exception("Well local storage unexpectedly accessed the region: " + method.Name));
        var reservoir = new BlockEntityWellHead { Pos = pos, Block = head };
        try { reservoir.FromTreeAttributes(tree, world); throw new Exception("Old well accepted."); }
        catch (InvalidDataException) { }
        try { reservoir.ToTreeAttributes(new TreeAttribute()); throw new Exception("Old well overwritten."); }
        catch (InvalidDataException) { }
        reservoir = new BlockEntityWellHead { Pos = pos, Block = head };
        var saved = new TreeAttribute();
        tree.SetString("seraphFormat", "seraph.release.well"); tree.SetInt("seraphVersion", 1);
        tree.SetInt("wellReservoirSchema", 1); tree.SetDouble("storageL", 80); tree.SetDouble("capacityL", 200);
        tree.SetBool("wellComplete", true); tree.SetInt("wellDepth", 2);
        tree.SetDouble("waterTemperature", 9); tree.SetDouble("waterSalt", 1.2);
        tree.SetDouble("waterHazard", .2);
        reservoir.FromTreeAttributes(tree, world);
        var draw = typeof(BlockEntityWellHead).GetMethod("TryDraw", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Require(!(bool)draw.Invoke(reservoir, [81d])! && !(bool)draw.Invoke(reservoir, [double.NaN])!, "Well overdraft accepted.");
        Require((bool)draw.Invoke(reservoir, [10d])!, "Local well water could not be drawn.");
        saved = new(); reservoir.ToTreeAttributes(saved);
        Require(saved.GetDouble("storageL") == 70 && reservoir.FillFraction > .3 && reservoir.FillFraction < .4,
            "Drawing did not reduce local storage/water height independently from the aquifer.");
        var legacyCapacity = new TreeAttribute();
        legacyCapacity.SetString("seraphFormat", "seraph.release.well"); legacyCapacity.SetInt("seraphVersion", 1);
        legacyCapacity.SetInt("wellReservoirSchema", 1); legacyCapacity.SetBool("wellComplete", true);
        legacyCapacity.SetInt("wellDepth", 2); legacyCapacity.SetDouble("storageL", 100);
        legacyCapacity.SetDouble("capacityL", 937.5); legacyCapacity.SetDouble("waterTemperature", 15);
        legacyCapacity.SetDouble("waterSalt", 0); legacyCapacity.SetDouble("waterHazard", 0);
        var legacyBatch = new Seraph.Core.Framework.WaterBatch { VolumeL = 100, TemperatureC = 15 };
        legacyCapacity.SetString("storedWater", System.Text.Json.JsonSerializer.Serialize(legacyBatch));
        new BlockEntityWellHead { Pos = pos, Block = head }.FromTreeAttributes(legacyCapacity, world);
        var reloaded = new BlockEntityWellHead { Pos = pos, Block = head };
        reloaded.FromTreeAttributes(saved, world);
        var again = new TreeAttribute(); reloaded.ToTreeAttributes(again);
        Require(again.GetDouble("storageL") == 70, "Reloading restored an instant full well.");
        var stored = System.Text.Json.JsonSerializer.Deserialize<Seraph.Core.Framework.WaterBatch>(again.GetString("storedWater"))!;
        Require(stored.VolumeL == 70 && stored.TemperatureC == 9 && stored.SaltGramsPerL == 1.2
            && stored.EntericHazardPerL == .2 && stored.Turbidity == .15,
            "Legacy well migration, draw or reload purified existing stored water.");
        var mixed = stored.Mix(new() { VolumeL = 30, TemperatureC = 19, Turbidity = .01,
            PathogensPerL = new Dictionary<string, double> { ["giardia"] = .4 } });
        again.SetDouble("storageL", 100); again.SetString("storedWater", System.Text.Json.JsonSerializer.Serialize(mixed));
        reloaded.FromTreeAttributes(again, world);
        var mixedSave = new TreeAttribute(); reloaded.ToTreeAttributes(mixedSave);
        var mixedReload = System.Text.Json.JsonSerializer.Deserialize<Seraph.Core.Framework.WaterBatch>(mixedSave.GetString("storedWater"))!;
        Require(mixedReload == mixed || mixedReload.VolumeL == 100 && mixedReload.TemperatureC == 12
            && Math.Abs(mixedReload.EntericHazardPerL - .14) < 1e-10
            && Math.Abs(mixedReload.PathogensPerL["giardia"] - .12) < 1e-10,
            "Stored full water batch did not conserve mixed quality across reload.");
        var replaced = new BlockEntityWellHead { Pos = pos, Block = head };
        var fresh = new TreeAttribute(); replaced.ToTreeAttributes(fresh);
        Require(fresh.GetDouble("storageL") == 0, "A replacement well head started filled.");
        var pump = new BlockEntityHandPump { Pos = pos, Block = new BlockHandPump { Code = new("vsslssmod:pumpbase") } };
        mixedSave.SetInt("pumpStage", 6);
        pump.FromTreeAttributes(mixedSave, world);
        var migrated = new TreeAttribute();
        pump.ToTreeAttributes(migrated);
        Require(pump.IsAssembled && migrated.GetInt("pumpStage") == 5 && migrated.GetBool("extraSleeve"),
            "Old full pump lost its second sleeve.");
        Require(pump.StorageL == 100 && pump.StoredWater.TemperatureC == 12,
            "Legacy pump state changed the actual well volume or water quality.");
        CheckPumpBaths(pos);
        var asset = new Vintagestory.Common.Asset(File.ReadAllBytes(Path.Combine(root, "assets/vsslssmod/shapes/block/handpump.json")),
            new("vsslssmod:shapes/block/handpump.json"), null!);
        var assets = RoutingProxy.Make(typeof(IAssetManager), (_, _) => asset);
        var api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (_, _) => assets);
        var pumpShape = BlockEntityHandPump.MovingParts(api);
        Require(pumpShape.Elements.Select(e => e.Name).SequenceEqual(new[] { "handle", "piston" }),
            "Stationary pump parts entered the animated mesh.");
        var baseGroup = ReadAsset("assets/vsslssmod/shapes/block/pumpbase.json").GetProperty("elements")[0];
        foreach (var fixture in new[] { "wellwall", "wellhead", "pumpbase" })
        {
            var soundJson = ReadAsset("assets/vsslssmod/blocktypes/" + fixture + ".json").GetProperty("sounds");
            Require(soundJson.TryGetProperty("place", out _) && soundJson.TryGetProperty("break", out _)
                && soundJson.TryGetProperty("hit", out _)
                && soundJson.GetProperty("place").GetString() == "game:block/loosestone"
                && soundJson.GetProperty("break").GetString() == "game:block/loosestone",
                fixture + " is missing valid stone block sounds.");
        }
        var drySound = BlockEntityHandPump.PumpSoundParams(pos, wet: false);
        var wetSound = BlockEntityHandPump.PumpSoundParams(pos, wet: true);
        Require(BlockEntityHandPump.WithinSoundRange(pos, pos.dimension, pos.X + .5 + 15, pos.Y + .5, pos.Z + .5)
            && BlockEntityHandPump.WithinSoundRange(pos, pos.dimension, pos.X + .5 + 16, pos.Y + .5, pos.Z + .5)
            && !BlockEntityHandPump.WithinSoundRange(pos, pos.dimension, pos.X + .5 + 17, pos.Y + .5, pos.Z + .5)
            && !BlockEntityHandPump.WithinSoundRange(pos, pos.dimension + 1, pos.X + .5, pos.Y + .5, pos.Z + .5),
            "Pump events are not confined to the sound radius and current dimension.");
        Require(File.Exists(Path.Combine(root, "assets/vsslssmod/sounds/effect/handpump.ogg"))
            && File.Exists(Path.Combine(root, "assets/vsslssmod/sounds/effect/handpump-water.ogg"))
            && drySound.ShouldLoop && wetSound.ShouldLoop && !drySound.RelativePosition && !wetSound.RelativePosition
            && !drySound.DisposeOnFinish && !wetSound.DisposeOnFinish
            && drySound.Location == new AssetLocation("vsslssmod:sounds/effect/handpump")
            && wetSound.Location == new AssetLocation("vsslssmod:sounds/effect/handpump-water")
            && drySound.Range == 16 && wetSound.Range == 16
            && drySound.ReferenceDistance == 2 && wetSound.ReferenceDistance == 2
            && drySound.SoundType == EnumSoundType.Sound && wetSound.SoundType == EnumSoundType.Sound
            && drySound.Position.X == pos.X + .5f,
            "Dry and flowing pump sounds are not separate, looping positional sounds with a finite range.");
        var assembled = ReadAsset("assets/vsslssmod/shapes/block/handpump.json").GetProperty("elements");
        Require(JsonElement.DeepEquals(assembled[0], baseGroup) && baseGroup.GetProperty("children").GetArrayLength() == 8,
            "Assembly changed the eight-piece pump base.");
        foreach (var part in baseGroup.GetProperty("children").EnumerateArray())
        {
            var from = part.GetProperty("from");
            var to = part.GetProperty("to");
            var top = part.GetProperty("faces").GetProperty("up");
            Require(top.GetProperty("texture").GetString() == "#stone" && top.GetProperty("uv").EnumerateArray().Select(x => x.GetDouble())
                .SequenceEqual(new[] { from[0].GetDouble()+8, from[2].GetDouble()+8, to[0].GetDouble()+8, to[2].GetDouble()+8 }),
                "Pump base top no longer samples a continuous cobblestone texture.");
        }
        var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (_, _) => null);
        pumpShape.InitForAnimations(logger, "handpump");
        var stroke = pumpShape.Animations.Single();
        Require(stroke.OnAnimationEnd == EnumEntityAnimationEndHandling.Repeat, "Pump grip no longer loops across strokes.");
        stroke.GenerateAllFrames(pumpShape.Elements, pumpShape.JointsById);
        Require(pumpShape.GetElementByName("handle").JointId != pumpShape.GetElementByName("piston").JointId
            && stroke.PrevNextKeyFrameByFrame.Length == 75, "Missing pump joints or animation frames.");
        var pumpAnimator = new ClientAnimator(() => 1, [stroke], pumpShape.Elements, pumpShape.JointsById) { CalculateMatrices = true };
        var action = new Dictionary<string, AnimationMetaData> { [stroke.Code] = new AnimationMetaData { Code = stroke.Code, Animation = stroke.Code }.Init() };
        float highestPiston = float.MinValue, lowestPiston = float.MaxValue;
        for (int frame = 0; frame < 225; frame++)
        {
            pumpAnimator.OnFrame(action, 1f / 30);
            var rod = ReadMatrix(pumpAnimator.GetPosebyName("活塞杆").AnimModelMatrix, 0).Translation;
            var headCenter = System.Numerics.Vector3.Transform(new(.125f, .125f, .125f),
                ReadMatrix(pumpAnimator.GetPosebyName("活塞头").AnimModelMatrix, 0));
            highestPiston = Math.Max(highestPiston, headCenter.Y);
            lowestPiston = Math.Min(lowestPiston, headCenter.Y);
            Require(Math.Abs(headCenter.X - .5f) < .0001f && Math.Abs(headCenter.Z - .5f) < .0001f
                && Math.Abs(rod.Y - headCenter.Y + 1.1f / 16) < .0001f,
                "Piston head or shaft moved off the well axis during the stroke.");
            var wood = ReadMatrix(pumpAnimator.GetPosebyName("木握柄").AnimModelMatrix, 0);
            var point = System.Numerics.Vector3.Transform(new(.04f, .034f, .31f), wood);
            var grip = BlockHandPump.GripBox;
            Require(point.X >= grip.X1 && point.X <= grip.X2 && point.Y >= grip.Y1 && point.Y <= grip.Y2
                && point.Z >= grip.Z1 && point.Z <= grip.Z2, $"Grip leaves selection on frame {frame}: {point}");
        }
        Require(Math.Abs(highestPiston - lowestPiston - .25f) < .01f, "Incorrect piston travel.");
        pumpShape = Shape.TryGet(api, asset.Location).Clone();
        var spout = pumpShape.GetElementByName("spout");
        Require(spout.Children is { Length: > 0 } parts && parts.All(part =>
            part.From is { } from && part.To is { } to && Enumerable.Range(0, 3).All(i => from[i] < to[i])),
            "A flat overlay overlaps a solid spout face.");
        pumpShape.Elements = [spout];
        var source = (Vintagestory.API.Client.ITexPositionSource)RoutingProxy.Make(typeof(Vintagestory.API.Client.ITexPositionSource),
            (m, _) => m.Name == "get_AtlasSize" ? new Size2i(1024, 1024) : new Vintagestory.API.Client.TextureAtlasPosition { x2 = 1, y2 = 1 });
        var tess = new Vintagestory.Client.NoObf.ShapeTesselator(null!, null!, null!, null!);
        foreach (var part in new[] { "pumphandle", "pumppiston", "pumpsleeve" })
        {
            var loc = new AssetLocation($"vsslssmod:shapes/item/{part}.json");
            var partAsset = new Vintagestory.Common.Asset(File.ReadAllBytes(Path.Combine(root, "assets/vsslssmod", loc.Path)), loc, null!);
            var manager = RoutingProxy.Make(typeof(IAssetManager), (_, _) => partAsset);
            var loader = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (_, _) => manager);
            tess.TesselateShape(part, Shape.TryGet(loader, loc), out var partMesh, source);
            Require(partMesh.VerticesCount > 8 && Enumerable.Range(0, 3).All(axis =>
                Enumerable.Range(0, partMesh.VerticesCount).Select(i => partMesh.xyz[i * 3 + axis]).Distinct().Count() > 1),
                "Flat pump item mesh: " + part);
        }
        tess.TesselateShape("pump-spout", pumpShape, out var spoutMesh, source);
        var tip = Enumerable.Range(0, spoutMesh.VerticesCount).MinBy(i => spoutMesh.xyz[3 * i + 2]);
        Require(spoutMesh.xyz[3 * tip + 2] is > .06f and < .11f && spoutMesh.xyz[3 * tip + 1] > 1,
            "Short spout moved relative to the centred pump.");
        Console.WriteLine($"PASS pump shaft, five-litre strokes, legacy sleeve refund, 3D item meshes and short spout ({spoutMesh.xyz[3 * tip + 2]:0.00} blocks)");
        Require(File.ReadAllText(Path.Combine(root, "ASSET-CREDITS.md")).Contains("audiopapkin", StringComparison.OrdinalIgnoreCase),
            "Hand pump sound asset or attribution is missing.");
        Require(File.ReadAllText(Path.Combine(root, "src/Seraph/World/BlockEntityHandPump.cs")).Contains(
            "EnsurePumpSound(client, data[8] > 0)", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "src/Seraph/World/BlockEntityHandPump.cs")).Contains(
                "pumpSound.Start()", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "src/Seraph/World/BlockEntityHandPump.cs")).Contains(
                "if (pumpSound is { IsDisposed: false, IsPlaying: true }) pumpSound.Stop()", StringComparison.Ordinal),
            "Hand pump sound does not start on pumping and stop when the hold ends.");
        CheckPumpArms(gamePath, logger);
        Console.WriteLine("PASS release well format rejection, draw bounds, physical water height, save reload and empty replacement heads");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    private static void CheckPumpBaths(BlockPos pumpPos)
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> handler) => (T)RoutingProxy.Make(typeof(T), handler);
        var cells = new Dictionary<BlockPos, BlockEntityBathtub>();
        var air = new Block { Code = new("game:air"), CollisionBoxes = [] };
        var chunk = Proxy<IWorldChunk>((_, _) => null);
        var accessor = Proxy<IBlockAccessor>((m, args) => m.Name switch {
            "GetBlock" => cells.GetValueOrDefault((BlockPos)args![0]!)?.Block ?? air,
            "GetBlockEntity" => cells.GetValueOrDefault((BlockPos)args![0]!),
            "GetChunkAtBlockPos" => chunk, _ => null });
        var claims = Proxy<ILandClaimAPI>((_, _) => true);
        var world = Proxy<IWorldAccessor>((m, _) => m.Name switch {
            "get_BlockAccessor" => accessor, "get_Claims" => claims, "get_Side" => EnumAppSide.Server, _ => null });
        var api = Proxy<ICoreAPI>((m, _) => m.Name == "get_World" ? world : null);
        var player = FixturePlayer.Make(new EntityPlayer(), null!);
        var pump = new BlockEntityHandPump { Pos = pumpPos, Api = api };
        var batch = new Seraph.Core.Framework.WaterBatch { VolumeL = 5, TemperatureC = 31, SaltGramsPerL = .4 };
        foreach (var copper in new[] { false, true })
        foreach (var y in new[] { 0, -1 })
        foreach (var offset in copper ? new[] { -1, 0, 1 } : new[] { 0, 1 })
        {
            cells.Clear();
            var master = pumpPos.AddCopy(-offset, y, -1);
            foreach (var x in copper ? new[] { -1, 0, 1 } : new[] { 0, 1 })
            {
                var pos = master.AddCopy(x, 0, 0);
                var name = copper ? x switch { -1 => "copperbathtub-part", 1 => "copperbathtub-end", _ => "copperbathtub" }
                    : x == 0 ? "bathtub" : "bathtub-part";
                cells[pos] = new BlockEntityBathtub { Api = api, Pos = pos, Block = new BlockBathtub {
                    Code = new("vsslssmod:" + name), BlockId = 5, CollisionBoxes = [new Cuboidf(0, 0, 0, 1, .75f, 1)] } };
            }
            var bath = cells[master];
            Require(pump.FillReceiver(player, batch, out var landing) == 5 && bath.WaterLitres == 5
                && bath.Water?.SaltGramsPerL == .4 && bath.Water.TemperatureC == 31 && landing > y && landing < y + .75,
                "Pump lost water or quality on bath section " + offset);
            bath.AcceptWater(batch with { VolumeL = bath.ReservoirCapacity - 7 });
            Require(pump.FillReceiver(player, batch, out _) == 2 && pump.FillReceiver(player, batch, out _) == 0,
                "A nearly full bath accepted the spilled portion.");
        }
    }

    private static void CheckPumpArms(string gamePath, ILogger logger)
    {
        var loc = new AssetLocation("game:shapes/entity/humanoid/seraph-faceless.json");
        var asset = new Vintagestory.Common.Asset(File.ReadAllBytes(Path.Combine(gamePath, "assets/game", loc.Path)), loc, null!);
        var assets = RoutingProxy.Make(typeof(IAssetManager), (_, _) => asset);
        var api = (ICoreAPI)RoutingProxy.Make(typeof(ICoreAPI), (_, _) => assets);
        var body = Shape.TryGet(api, loc);
        body.InitForAnimations(logger, "pump-operator");
        var idle = body.Animations.First(a => a.Code == "idle2");
        idle.GenerateAllFrames(body.Elements, body.JointsById);
        var animator = new ClientAnimator(() => 1, [idle], body.Elements, body.JointsById) { CalculateMatrices = true };
        animator.OnFrame(new() { [idle.Code] = new AnimationMetaData { Code = idle.Code, Animation = idle.Code }.Init() }, .03f);
        foreach (var (side, hand) in new[] { ("L", "LeftHand"), ("R", "RightHand") })
        {
            var lower = animator.GetPosebyName("LowerArm" + side);
            var joint = lower.ForElement.JointId;
            var before = ReadMatrix(animator.Matrices, 16 * joint);
            var wrist = ReadMatrix(animator.GetAttachmentPointPose(hand).AnimModelMatrix, 0).Translation;
            System.Numerics.Matrix4x4.Invert(before, out var inverse);
            var bindWrist = System.Numerics.Vector3.Transform(wrist, inverse);
            var target = wrist + new System.Numerics.Vector3(.04f, .12f, .03f);
            Seraph.Client.PumpHandPose.AimArm(animator, "UpperArm" + side, "LowerArm" + side, hand, target);
            var drawn = System.Numerics.Vector3.Transform(bindWrist, ReadMatrix(animator.Matrices, 16 * joint));
            Require(System.Numerics.Vector3.Distance(target, drawn) < .001f, $"Pump {hand} missed grip: {target} vs {drawn}.");
        }
        Console.WriteLine("PASS native Seraph left and right arm skinning reaches both grip targets");
    }

    private static System.Numerics.Matrix4x4 ReadMatrix(float[] data, int offset) =>
        System.Runtime.InteropServices.MemoryMarshal.Read<System.Numerics.Matrix4x4>(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan(offset, 16)));
}


