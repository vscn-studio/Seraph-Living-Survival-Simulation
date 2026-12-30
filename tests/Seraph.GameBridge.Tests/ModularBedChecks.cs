using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Seraph.Client;
using Seraph.Core.Framework;
using Seraph.Core.Simulation;
using Seraph.Core.State;
using Seraph.World;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

internal static class ModularBedChecks
{
    private static Assembly Load(ZipArchive zip, string dll)
    {
        using var entry = zip.GetEntry(dll)!.Open();
        using var buffer = new MemoryStream();
        entry.CopyTo(buffer);
        buffer.Position = 0;
        return AssemblyLoadContext.Default.LoadFromStream(buffer);
    }

    internal static void Run(string archive, string library)
    {
        using var arl = ZipFile.OpenRead(library);
        using var zip = ZipFile.OpenRead(archive);
        var rendering = Load(arl, "AttributeRenderingLibrary.dll");
        var beds = Load(zip, "ModularBeds.dll");
        object Make(string name) => Activator.CreateInstance(beds.GetType("ModularBeds." + name, true)!)!;
        var blocks = new Dictionary<string, BlockBed>();
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("assets/modularbeds/blocktypes/") && e.Name.EndsWith(".json")))
        {
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream);
            var family = json.RootElement.GetProperty("code").GetString()!;
            var type = json.RootElement.GetProperty("class").GetString() switch {
                "ModularBedsDoubleFrame" => "BlockDoubleBed", "ModularBedsFeatherRoll" => "BlockFeatherRoll",
                "ModularBedsFrame" => "BlockModularBed", _ => throw new Exception(family)
            };
            var group = json.RootElement.GetProperty("variantgroups")[0];
            foreach (var value in group.GetProperty("states").EnumerateArray())
            {
                var state = value.GetString()!;
                var bed = (BlockBed)Make(type);
                bed.Code = new($"modularbeds:{family}-{state}-{(type == "BlockDoubleBed" ? "right-" : "")}head-north");
                bed.Attributes = JsonObject.FromJson("{\"sleepEfficiency\":0.92}");
                bed.VariantStrict[group.GetProperty("code").GetString()!] = state;
                bed.VariantStrict["part"] = "head";
                bed.VariantStrict["side"] = "north";
                if (type == "BlockDoubleBed") bed.VariantStrict["lane"] = "right";
                var surface = ModularBedComfort.Resolve(bed, null, null);
                Require(surface is { Quality: >= 0 and <= 1, Breathability: >= 0 and <= 1 }
                    && (surface.Value.Quality == 0) == (state is "unassembled" or "nailed" or "bare"), bed.Code.ToString());
                blocks.Add(family + "-" + state, bed);
            }
        }
        Require(blocks.Count == 485, $"Unexpected number of bed states {blocks.Count}.");
        SleepSurface Resolve(string code) => BedRestProperties.Surface(blocks[code]);
        Require(Resolve("featherroll-feather").Quality < Resolve("bed-feather").Quality
            && Resolve("doublemattress-spring").Quality < Resolve("doublebed-spring").Quality
            && Resolve("bed-hay").Quality < Resolve("bed-feather").Quality
            && Resolve("bed-feather").Quality < Resolve("bed-spring").Quality
            && Resolve("bed-spring").Quality < Resolve("slattedbed-spring").Quality
            && Resolve("slattedbed-spring").Quality < Resolve("sturdybed-spring").Quality, "Frame or mattress ordering failed.");

        BlockEntityBed Seat(string code, string topper)
        {
            var wide = code.StartsWith("double");
            var seat = (BlockEntityBed)Make(wide ? "DoubleSeat" : "BlockEntityModularBed");
            seat.Block = blocks[code];
            seat.Pos = new(8, 2, 4, 1);
            var stack = new ItemStack(new Item { Code = new(topper) });
            if (wide) seat.GetType().GetField("Topper")!.SetValue(seat, stack);
            else seat.GetType().GetProperty("TopperStack")!.SetValue(seat, stack);
            return seat;
        }
        var summer = Seat("slattedbed-springpillowfeather", "modularbeds:linentopper-single");
        var winter = Seat("doublesturdybed-featherfurcoverpillowbearpolar", "game:hide-pelt-huge");
        var left = Seat("doublesturdybed-featherfurcover", "game:hide-pelt-huge");
        left.Block.VariantStrict["lane"] = "left";
        left.Block.Code = new(left.Block.Code.ToString().Replace("-right-", "-left-"));
        SleepSurface Installed(BlockEntityBed seat) => BedRestProperties.Surface(seat.Block, seat);
        var light = Installed(summer);
        var warm = Installed(winter);
        Require(light.Quality == .95 && warm.Quality == .94 && Installed(left).Quality == .92
            && warm.InsulationClo > light.InsulationClo && light.Breathability > warm.Breathability,
            $"Topper or lane-specific pillow missing: {light}, {warm}, {Installed(left)}.");
        var feet = blocks["doublesturdybed-featherfurcoverpillowbearpolar"];
        feet.VariantStrict["part"] = "feet";
        var accessor = (IBlockAccessor)RoutingProxy.Make(typeof(IBlockAccessor), (m, args) =>
            m.Name == "GetBlockEntity" && winter.Pos.Equals(args![0]) ? winter : throw new Exception("Wrong lane or dimension."));
        var world = (IWorldAccessor)RoutingProxy.Make(typeof(IWorldAccessor), (m, _) =>
            m.Name == "get_BlockAccessor" ? accessor : throw new Exception(m.Name));
        Require(ModularBedComfort.Seat(feet, world, winter.Pos.AddCopy(BlockFacing.NORTH)) == winter, "Foot lookup failed.");
        feet.VariantStrict["part"] = "head";

        var wool = Seat("doublebed-springcover", "modularbeds:linentopper-double");
        var cloth = Installed(wool);
        var behaviorType = rendering.GetType("AttributeRenderingLibrary.BlockEntityBehaviorShapeTexturesFromAttributes", true)!;
        var behavior = (BlockEntityBehavior)Activator.CreateInstance(behaviorType, [wool])!;
        wool.Behaviors.Add(behavior);
        var variants = behaviorType.GetProperty("Variants")!.GetValue(behavior)!;
        foreach (var (key, value) in new[] { ("blanket", "wool"), ("topper", "linen") })
            variants.GetType().GetMethod("Set", [typeof(string), typeof(string)])!.Invoke(variants, [key, value]);
        var held = new ItemStack(wool.Block);
        variants.GetType().GetMethod("ToStack")!.Invoke(variants, [held]);
        Require(Installed(wool).InsulationClo > cloth.InsulationClo && Installed(wool) == BedRestProperties.Surface(wool.Block, held: held),
            "Held bedding and right-side material differed.");
        Tooltips(wool);
        Console.WriteLine($"PASS {blocks.Count} Modular Beds frame and mattress states, fitted toppers, lane, wool and carried materials");
        Seasons(light, warm);
        // The real double-bed interaction checks both lanes and all four blocks before mounting.
        var parts = new Dictionary<BlockPos, Block>();
        var seats = new Dictionary<BlockPos, BlockEntityBed>();
        foreach (var head in new[] { left, winter })
        {
            head.Pos = new(head == left ? 0 : 1, 0, 0, 0);
            var foot = (BlockBed)Make("BlockDoubleBed");
            foot.Code = new(head.Block.Code.ToString().Replace("-head-", "-feet-"));
            foreach (var variant in head.Block.Variant) foot.VariantStrict[variant.Key] = variant.Value;
            foot.VariantStrict["part"] = "feet";
            parts[head.Pos] = head.Block;
            parts[head.Pos.AddCopy(BlockFacing.NORTH)] = foot;
            seats[head.Pos] = head;
        }
        var bedParts = (IBlockAccessor)RoutingProxy.Make(typeof(IBlockAccessor), (m, args) => m.Name switch {
            "GetBlock" => parts[(BlockPos)args![0]!],
            "GetBlockEntity" => seats.GetValueOrDefault((BlockPos)args![0]!),
            "MarkBlockEntityDirty" => null,
            _ => throw new Exception(m.Name)
        });
        BedRestChecks.Run(modular: winter, bedParts: bedParts);
    }

    private static void Tooltips(BlockEntityBed seat)
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> call) => (T)RoutingProxy.Make(typeof(T), call);
        var accessor = Proxy<IBlockAccessor>((m, _) => m.Name switch {
            "GetBlockEntity" => seat, "GetBlock" => seat.Block, "GetDecors" or "GetClimateAt" => null,
            _ => throw new Exception(m.Name)
        });
        var calendar = Proxy<IGameCalendar>((m, _) => m.Name == "get_HoursPerDay" ? 24f : throw new Exception(m.Name));
        var world = Proxy<IClientWorldAccessor>((m, _) => m.Name switch {
            "get_BlockAccessor" => accessor, "get_Blocks" => new[] { seat.Block }, "get_Calendar" => calendar,
            _ => throw new Exception(m.Name)
        });
        Action? loaded = null;
        var events = Proxy<IClientEventAPI>((m, a) => {
            if (m.Name == "add_LevelFinalize") loaded += (Action)a![0]!;
            else if (m.Name == "remove_LevelFinalize") loaded -= (Action)a![0]!;
            else throw new Exception(m.Name);
            return null;
        });
        var api = Proxy<ICoreClientAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_Event" => events, _ => throw new Exception(m.Name)
        });
        var packet = new ServerSnapshot { BedRest = new() {
            SleepAdmission = (int)SleepAdmission.Ready, PressureRecoveryPerGameHour = .25,
            FatigueRecoveryPerGameHour = .125, EnvironmentEfficiency = 1
        } };
        using var hud = new NativeWaterInfoHud(api, _ => "", () => packet);
        loaded!();
        loaded();
        var text = seat.Block.GetPlacedBlockInfo(world, seat.Pos, null!);
        var duration = Lang.Get("Lets you sleep for up to {0} hours", Math.Round(.92f * 24 / 2f, 2));
        Require(text.Contains("床铺保暖") && text.Contains("Quilted Linen Topper") && text.Contains("Wood:")
            && !text.Contains(" hours") && !text.Contains(duration) && text.Split("基础舒适度").Length == 2, text);
        packet.BedRest.SleepAdmission = (int)SleepAdmission.Vanilla;
        var original = seat.Block.GetPlacedBlockInfo(world, seat.Pos, null!);
        Require(original.Contains(duration) && original.Contains("Topper: +1 hours"), original);
    }

    private static void Seasons(SleepSurface light, SleepSurface warm)
    {
        var cold = EnvironmentSample.Neutral with { AirTemperatureC = -5, RadiantTemperatureC = -5,
            ColdExposureByRegion = new Dictionary<string, double> { ["head-neck"] = 1, ["left-foot"] = 1 } };
        var hot = EnvironmentSample.Neutral with { AirTemperatureC = 34, RadiantTemperatureC = 34, RelativeHumidity = .2 };
        SleepConditions At(EnvironmentSample e, SleepSurface bed) =>
            BedRestProperties.Evaluate(e, 0, false, false, 0, 0, 0, sleeping: true).WithBedding(bed);
        double Quality(EnvironmentSample e, SleepSurface bed) => At(e, bed).Quality(bed.Quality);
        Require(Quality(cold, warm) > Quality(cold, light) && Quality(hot, warm) < Quality(hot, light)
            && At(hot, light).Factors.HasFlag(SleepFactors.CoolBedding)
            && Quality(hot, light) > Quality(hot with { RelativeHumidity = .95 }, light)
            && Quality(cold, warm) > Quality(cold with { RainFilmInflowKgPerSecond = .001 }, warm)
            && SleepBenefits.FromQuality(Quality(hot, light)).DiseaseRecovery > SleepBenefits.FromQuality(Quality(hot, warm)).DiseaseRecovery,
            "Seasonal comfort or quality benefits failed.");
        var covered = BedRestProperties.SleepBoundary(cold, warm, false, false);
        Require(covered.Validate() is null && covered.ColdExposureByRegion["left-foot"] == .25
            && covered.ColdExposureByRegion["head-neck"] == 1 && cold.ColdExposureByRegion["left-foot"] == 1
            && BedRestProperties.SleepBoundary(cold, warm, true, false) == cold
            && BedRestProperties.SleepBoundary(cold, warm, false, true).ClothingInsulationClo < covered.ClothingInsulationClo
            && BedRestProperties.SleepBoundary(cold, new(.95), false, false) == cold, "Exposure or wet bedding boundary failed.");
        var kernel = new SimulationKernel(BodyProfile.Default);
        var inputs = new StepInputs { IsSleeping = true, SleepQuality = .9 };
        var bundled = kernel.Advance(BodyState.Create(), covered, inputs, 8);
        var bare = kernel.Advance(BodyState.Create(), cold, inputs, 8);
        Require(bundled.Accepted && bare.Accepted && bundled.State.SkinTemperatureC > bare.State.SkinTemperatureC,
            "Bedding did not reduce heat loss in the thermal kernel.");
        Console.WriteLine($"PASS actual heat exchange and frost coverage. Light/fur quality at -5 C {Quality(cold, light):P1}/{Quality(cold, warm):P1}, 34 C {Quality(hot, light):P1}/{Quality(hot, warm):P1}");
    }

    private static void Require(bool condition, string reason) { if (!condition) throw new Exception(reason); }
}
