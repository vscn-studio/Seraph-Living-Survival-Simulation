using Seraph.Server;
using Seraph.Network;
using Vintagestory.API.Client;
using Seraph.Core.Framework;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using HarmonyLib;
using static Seraph.Server.ScentCoordinator;
using Vintagestory.API.Common;
using System.Reflection;
using Vintagestory.API.Server;
using System.Runtime.Loader;

internal static class ScentBridgeChecks
{
    internal static void Run(string? butchering)
    {
        static ItemStack Stack(string code) => new(new Item { Code = new AssetLocation(code) });
        var meat = Stack("game:redmeat-raw");
        meat.StackSize = 32;
        if (FoodRange(meat, 1) is <= 40 or >= 56) throw new Exception("Diminishing quantities");
        meat.StackSize = 1;
        meat.Attributes.SetFloat("weightKg", 1);
        if (FoodRange(meat, 1) <= 40) throw new Exception("Physical mass ignored");
        meat.Attributes.RemoveAttribute("weightKg");
        var temp = new Vintagestory.API.Datastructures.TreeAttribute();
        temp.SetFloat("temperature", -5);
        meat.Attributes["temperature"] = temp;
        if (FoodRange(meat, 1) >= 40) throw new Exception("Cold meat did not lose odor");
        meat.Attributes.RemoveAttribute("temperature");
        meat.Attributes.SetFloat("freshness", .1f);
        if (FoodRange(meat, 1) <= 40) throw new Exception("Decay ignored");
        meat.Attributes.RemoveAttribute("freshness");
        const double mask = .35;
        if (ScentCoordinator.FoodRange(meat, 1, 1) != 40 || ScentCoordinator.FoodRange(meat, .7, 1) != 28
            || Math.Abs(ScentCoordinator.FoodRange(meat, .2, mask) - 2.8) > 1e-6
            || ScentCoordinator.FoodRange(Stack("butchering:deadwolf-skinned"), 1, 1) != 60
            || ScentCoordinator.FoodRange(Stack("butchering:guts"), 1, 1) != 50
            || ScentCoordinator.FoodRange(Stack("butchering:bloodportion"), 1, 1) != 45
            || ScentCoordinator.FoodRange(Stack("game:fish-raw"), 1, 1) != 30
            || ScentCoordinator.FoodRange(Stack("game:bonemarrow"), 1, 1) != 35)
            throw new Exception("Inventory scent range or masking mismatch.");
        foreach (var code in new[] { "redmeat-cooked", "fish-smoked", "fish-cured", "bushmeat-dried", "fish-salted",
            "fishingrod", "creature-fish-reef", "bloodstone", "rot", "compost", "meathook" })
            if (ScentCoordinator.FoodRange(Stack(code), 1, 1) != 0) throw new Exception("False scent from " + code);
        Console.WriteLine("PASS raw food, preservation, nested storage and masking");
        var pos = new EntityPos();
        bool Responds(SourceKind kind, double range, double distance, ScentResponse response,
            bool scavenger = false, double wind = 0, int dimension = 0)
            => double.IsFinite(Rank(new(-distance, 0, 0, dimension, kind, range), pos, response, scavenger, wind, 0));
        const ScentResponse hunter = ScentResponse.Aggressive, prey = ScentResponse.Avoid, curious = ScentResponse.Curious;
        if (!Responds(SourceKind.Carrier, 40, 59, hunter, wind: 1)
            || Responds(SourceKind.Carrier, 40, 21, hunter, wind: -1)
            || !Responds(SourceKind.Trail, 18, 17, hunter)
            || Responds(SourceKind.Trail, 18, 17, hunter, dimension: 1)
            || !Responds(SourceKind.Blood, 30, 30, hunter)
            || !Responds(SourceKind.Blood, 30, 31, hunter, wind: 1)
            || Responds(SourceKind.Blood, 30, 31, hunter, wind: -1)
            || Responds(SourceKind.Waste, 25, 20, curious, true, wind: -1)
            || Responds(SourceKind.Blood, 30, 2, curious)
            || !Responds(SourceKind.Carrier, 30, 5, curious)
            || !Responds(SourceKind.Carcass, 60, 12, prey)
            || Responds(SourceKind.Bait, 40, 5, prey)
            || !Responds(SourceKind.Bait, 40, 5, hunter)
            || !Responds(SourceKind.Waste, 25, 24, curious, true)
            || Responds(SourceKind.Waste, 15, 16, curious, true)
            || Responds(SourceKind.Fire, 12, 2, ScentResponse.Ignore, wind: 1)
            || !Responds(SourceKind.Fire, 12, 17, prey, wind: 1)
            || !double.IsFinite(Rank(new(-20, 0, 0, 0, SourceKind.Fire, 12), pos, prey, false, 1, 0, courage: 0))
            || double.IsFinite(Rank(new(-20, 0, 0, 0, SourceKind.Fire, 12), pos, prey, false, 1, 0, courage: 1))
            || Responds(SourceKind.Fire, 12, 17, hunter, wind: 1)
            || double.IsFinite(Rank(new(0, 41, 0, 0, SourceKind.Carrier, 40), pos, hunter, false, 0, 0))
            || double.IsFinite(Rank(new(30, 0, 0, 0, SourceKind.Carrier, 40), pos, hunter, false, 0, 0, .1)))
            throw new Exception("Animal scent response mismatch.");
        if (!ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:wolf-eurasian-baby-male"), curious, SourceKind.Carcass)
            || !ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:wolf-eurasian-baby-male"), curious, SourceKind.GroundCarcass)
            || !ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:wolf-eurasian-baby-male"), curious, SourceKind.Bait)
            || !ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:hyena-spotted-baby-male"), curious, SourceKind.Bait)
            || !ScentCoordinator.IsCarrion(SourceKind.GroundCarcass)
            || ScentCoordinator.IsCarrion(SourceKind.Bait)
            || ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:wolf-eurasian-adult-male"), curious, SourceKind.Carcass)
            || ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:wolf-eurasian-baby-male"), hunter, SourceKind.Carcass)
            || ScentCoordinator.StopsShortForJuvenile(new AssetLocation("game:wolf-eurasian-baby-male"), curious, SourceKind.Trail))
            throw new Exception("Juvenile carrion inspection distance mismatch.");
        if (NeedsDragging(4, 76) || !NeedsDragging(150, 76) || !NeedsDragging(double.NaN, 76)
            || PullLength(2, 0) != 0 || PullLength(1, .3) != 0 || PullLength(3, 1) > .45)
            throw new Exception("Carcass grip did not respect weight, slack or actual displacement.");
        foreach (var external in new[] { 1d, .9, .6 })
        {
            var combined = external * WildlifeMobility(1, .5, true, 0, external);
            if (Math.Abs(combined - Math.Min(.775, external)) > 1e-6
                || Math.Abs(external * WildlifeMobility(.72, .5, true, 1, external) - .72 * .65 * combined) > 1e-6)
                throw new Exception("A bleeding animal was slowed multiple times for one wound.");
        }
        if (WildlifeMobility(1, 1, false, 0, 1) != 1 || WildlifeMobility(1, 1, true, 0, 1) >= 1
            || BurstSpeed(.6, 1.1, 3000) != 1.1 || Math.Abs(BurstSpeed(.6, 1.1, 4000) - .85) > 1e-6
            || BurstSpeed(.6, 1.1, 5000) != .6 || BurstSpeed(.6, 1.1, 9000) != .6)
            throw new Exception("Wildlife movement or post-impact burst timing mismatch.");
        CheckHunting();
        if (!ScentCoordinator.ShouldRecover(.87, .88, false)
            || !ScentCoordinator.ShouldRecover(.9, .7, true)
            || ScentCoordinator.ShouldRecover(.7, .52, true)
            || ScentCoordinator.ShouldRecover(.7, .7, false))
            throw new Exception("Wildlife fatigue recovery hysteresis mismatch.");
        var interceptLeft = ScentCoordinator.PackIntercept(0, 0, 10, 0, 1, 4);
        var interceptRight = ScentCoordinator.PackIntercept(0, 0, 10, 0, 2, 4);
        var interceptRear = ScentCoordinator.PackIntercept(0, 0, 10, 0, 3, 4);
        if (interceptLeft.SquareDistanceTo(interceptRight) < 20 || interceptRear.X >= 0
            || ScentCoordinator.PackIntercept(0, 0, 10, 0, 0, 4).SquareDistanceTo(new Vec3d(0, 0, 0)) != 0)
            throw new Exception("Pack hunters did not receive separated intercept positions.");
        if (AttackGeometry(0, 3, 0, 0, 1, true) || AttackGeometry(0, -1, 0, 0, 1, true)
            || AttackGeometry(0, 1, 2, 0, 1, true) || !AttackGeometry(0, 1.2, .2, 0, 1, true))
            throw new Exception("A bite ignored reach, height, or facing.");
        if (!ScentCoordinator.HostileToPlayer("aggressive", false)
            || !ScentCoordinator.HostileToPlayer("passive", true)
            || ScentCoordinator.HostileToPlayer("passive", false)
            || ScentCoordinator.HostileToPlayer("off", true))
            throw new Exception("Predators lost natural aggression or retaliation when globally passive.");
        if (DangerDistance("wolf-eurasian-adult-male") != 2
            || DangerDistance("hyena-spotted-adult-male") != 1.8
            || DangerDistance("bear-brown-adult-male") != 2
            || !InsideTorchCounterRing("wolf-eurasian-adult-male", 2)
            || InsideTorchCounterRing("wolf-eurasian-adult-male", 2.01)
            || !HasAreaFireCover("Evade", SourceKind.Fire)
            || HasAreaFireCover("Flee", SourceKind.GroundTorch)
            || !IsCarrion(SourceKind.PlayerCorpse))
            throw new Exception("Predator danger thresholds, torch inner ring or player corpse carrion rules mismatch.");
        if (ScentCoordinator.ShortTaskName("AiTaskSeekEntity") != "SeekEntity"
            || ScentCoordinator.ShortTaskName("wander") != "wander"
            || ScentModel.ResponseForAnimal("flocks:crow") != ScentResponse.Curious
            || ScentModel.ResponseForAnimal("flocks:eagle") == ScentResponse.Aggressive
            || ScentModel.ResponseForAnimal("flocks:mouse") != ScentResponse.Avoid
            || ScentModel.ResponseForAnimal("equusferus:wildhorse") != ScentResponse.Avoid)
            throw new Exception("Modded wildlife task labels or broad diet profiles mismatch.");
        if (WindDirection(.3, 0) != "e" || WindDirection(-.3, 0) != "w" || WindDirection(0, -1) != "n"
            || WindDirection(.3, .3) != "se" || WindDirection(0, 0) != "calm")
            throw new Exception("Wind bearing mismatch.");
        if (!ScentModel.FoodRole("game:wolf-eurasian-adult-male").HasFlag(FoodChainRole.Predator)
            || !ScentModel.FoodRole("game:deer-female").HasFlag(FoodChainRole.Herbivore)
            || !ScentModel.CanHunt("game:wolf-eurasian-adult-male", "game:rabbit-baby-female")
            || !ScentModel.FoodRole("mod:fancy-rat").HasFlag(FoodChainRole.SmallPrey)
            || !ScentModel.CanHunt("game:fox-red-adult-male", "mod:fancy-rat")
            || !double.IsFinite(ScentCoordinator.Rank(new(5, 0, 0, 0, SourceKind.LivePrey, 18, Owner: "mod:fancy-rat", ItemId: 12),
                new EntityPos(), ScentResponse.Curious, true, 0, 0, 1, .5, liveHunter: true))
            || ScentModel.CanHunt("game:wolf-eurasian-baby-male", "game:rabbit-baby-female")
            || ScentModel.ResponseForAnimal("game:boar-adult-male") != ScentResponse.Aggressive
            || ScentModel.AgeMobility("game:wolf-eurasian-baby-male") >= 1
            || ScentModel.CanHunt("game:rabbit-baby-female", "game:deer-female")
            || ScentCoordinator.Rank(new(5, 0, 0, 0, SourceKind.LivePrey, 18, Owner: "deer-female", ItemId: 12),
                new EntityPos(), hunter, false, 0, 0) == double.NegativeInfinity)
            throw new Exception("Live food-chain roles or prey ranking mismatch.");
        if (ScentCoordinator.TerritoryRadius(1, 0) != 24
            || ScentCoordinator.TerritoryRadius(8, 8) != 72
            || ScentCoordinator.SpeciesKey("wolf-eurasian-adult-male") != "wolf"
            || ScentCoordinator.SpeciesKey("--fox--cub") != "fox" || ScentCoordinator.SpeciesKey("---") != "---"
            || !Young("fox-cub") || Young("fox-cubby") || !Young("lamb-white")
            || ScentCoordinator.MigrationPressure("deer", 1, -10) <= 0
            || ScentCoordinator.MigrationPressure("rabbit", 1, -10) != 0)
            throw new Exception("Wildlife territory and migration model mismatch.");
        if (!Young("wolf-eurasian-baby-male") || Young("wolf-eurasian-adult-female")
            || ScentModel.AgeMobility("wolf-eurasian-baby-male") >= ScentModel.AgeMobility("wolf-eurasian-adult-male")
            || MigrationPressure("deer-red", 10, 9) < .65 || MigrationPressure("deer-red", 6, 9) <= 0 || MigrationPressure("deer-red", 6, 9) >= .65
            || TrailPreference(new Block { Code = new("desirepaths:soilpath-medium-0"), WalkSpeedMultiplier = 1.2f }) < 1.9
            || TrailPreference(new Block { Code = new("game:stone"), WalkSpeedMultiplier = 1.2f }) != 0)
            throw new Exception("Age, migration or DesirePaths preference mismatch.");
        if (MigrationProgress(24, 24) != 0 || MigrationProgress(24, 3) != 1
            || MigrationProgress(24, 13.5) != .5f || MigrationProgress(0, 0) != 0)
            throw new Exception("Migration progress is not the remaining distance to this leg's arrival radius.");
        var view = new Vec3f(1, 0, 0);
        if (!Seraph.Client.ScentHud.AimedAt(new(), view, new(3, .1, 0))
            || Seraph.Client.ScentHud.AimedAt(new(), view, new(-1, 0, 0))
            || Seraph.Client.ScentHud.AimedAt(new(), view, new(3, 1, 0))
            || Seraph.Client.ScentHud.AimedAt(new(), view, new(7, 0, 0)))
            throw new Exception("Bait targeting mismatch.");
        var sealedAir = MicroclimateAdapter.DraftFactor(0, 64, 0);
        var flue = MicroclimateAdapter.DraftFactor(0, 64, 1);
        if (sealedAir >= .1 || flue < .6 || flue >= MicroclimateAdapter.DraftFactor(1, 64, 1))
            throw new Exception("Flue draft did not respond to vents.");
        if (!Edible(meat) || Edible(Stack("game:redmeat-cooked")) || Edible(Stack("butchering:deadwolf-skinned")))
            throw new Exception("Unsafe animal meal selection.");
        var playerBody = new EntityAgent { Code = new("dead:playercorpse"), Alive = true };
        if (!AvailableCorpse(playerBody) || !Responds(SourceKind.PlayerCorpse, 48, 12, hunter)
            || !Responds(SourceKind.PlayerCorpse, 48, 12, curious, true) || Responds(SourceKind.PlayerCorpse, 48, 12, prey))
            throw new Exception("Unexpected scavenger response to a Dead player corpse.");
        foreach (var key in new[] { "carried", "dragged", "deadstowed", "deadhanging", "deaddying", "vsslssmodCarcassConsumed" })
        {
            playerBody.WatchedAttributes.SetBool(key, true);
            if (AvailableCorpse(playerBody)) throw new Exception("Corpse still available with " + key);
            playerBody.WatchedAttributes.SetBool(key, false);
        }
        playerBody.Alive = false;
        if (AvailableCorpse(playerBody)) throw new Exception("Expired player corpse remained edible.");
        Console.WriteLine("PASS Dead corpse detection, transport exclusions and expiration");
        if (Math.Abs(CarcassWeightAfterBite(.8f, out var exhausted) - .68f) > .001 || exhausted
            || Math.Abs(CarcassWeightAfterBite(.08f, out exhausted) - .05f) > .001 || !exhausted)
            throw new Exception("Carcass bite weight did not reach the native remains threshold.");
        var corpse = Stack("butchering:deadpig-male-eurasian-normal-1-dead");
        corpse.Attributes.SetFloat("animalWeight", .8f);
        if (!IsCarcassStack(corpse) || FoodRange(corpse, 1) >= 60)
            throw new Exception("Butchering corpse was not recognized as a weighted carrion source.");
        corpse.Attributes.SetFloat("vsslssmodCarcassRemaining", .05f);
        if (FoodRange(corpse, 1) >= 4) throw new Exception("Consumed corpse kept its full scent range.");
        corpse.Attributes.SetBool("vsslssmodCarcassConsumed", true);
        if (IsCarcassStack(corpse)) throw new Exception("Consumed corpse remained edible to wildlife.");
        if (Seraph.Client.ScentDebugRenderer.SegmentDistanceSquared(5, 3, 0, 0, 10, 0) != 9
            || Seraph.Client.ScentDebugRenderer.SegmentDistanceSquared(-1, 0, 0, 0, 10, 0) != 1)
            throw new Exception("Scent curve picking extended beyond segment.");
        var body = new Seraph.Client.ScentDebugRenderer.Box(400, 200, 600, 500);
        if (!Seraph.Client.ScentDebugRenderer.PlaceAbove(body, 120, 36, 1280, 10, [body], out var tag)
            || tag.Bottom > body.Top - 10 || tag.Overlaps(body)
            || !Seraph.Client.ScentDebugRenderer.PlaceAbove(body, 120, 36, 1280, 10, [tag], out var higher)
            || higher.Bottom >= tag.Top
            || !Seraph.Client.ScentDebugRenderer.PlaceAbove(body, 300, 140, 1280, 10, [new(590, 10, 820, 190)], out var shifted)
            || shifted.Right > 590 || shifted.Right < body.Mid
            || Seraph.Client.ScentDebugRenderer.PlaceAbove(body with { Top = 5 }, 120, 36, 1280, 10, [], out _))
            throw new Exception("Wildlife tag overlaps another label or the animal.");
        var near = new Seraph.Client.ScentDebugRenderer.Clip(0, -1, -.1);
        var far = new Seraph.Client.ScentDebugRenderer.Clip(0, .5, 8);
        if (!Seraph.Client.ScentDebugRenderer.ClipSegment(ref near, ref far)
            || near.W < .049 || Math.Abs(near.Y) > near.W + .0001) throw new Exception("Foot trail clipped at camera.");
        near = new(-2, 0, 1); far = new(3, 0, 1);
        if (!Seraph.Client.ScentDebugRenderer.ClipSegment(ref near, ref far) || near.X != -1 || far.X != 1)
            throw new Exception("Trail crossing the whole viewport was lost.");
        var crowded = Enumerable.Range(1, 85).Select(i => new Source(1, 0, 0, 0, SourceKind.Bait, 20))
            .Append(new(50, 0, 0, 0, SourceKind.Carrier, 40, 3, "me"))
            .Append(new(65, 0, 0, 0, SourceKind.Trail, 40, 3, "me"));
        var visible = DebugSources(crowded, pos, "me").ToArray();
        if (visible.Length != 64 || visible[^1].Kind != SourceKind.Carrier || visible[^2].Kind != SourceKind.Trail)
            throw new Exception("Local trail crowded out or linked backwards.");
        using var bytes = new MemoryStream();
        ProtoBuf.Serializer.Serialize(bytes, new Seraph.Network.ScentDebugFrame { Dimension = 3, Status = "preview",
            Markers = [new() { AnimalId = 45, Detail = "嗅闻", WindX = .25, Kind = "trail" }, new() { Previous = 1, Range = 48, Self = true, Kind = "carrier" }] });
        bytes.Position = 0;
        var frame = ProtoBuf.Serializer.Deserialize<Seraph.Network.ScentDebugFrame>(bytes);
        if (frame.Dimension != 3 || frame.Status != "preview" || !frame.Markers[1].Self || frame.Markers.Length != 2 || frame.Markers[0].Detail != "嗅闻"
            || frame.Markers[1].Previous != 1 || frame.Markers[0].WindX != .25
            || frame.Markers[0].Kind != "trail" || frame.Markers[1].Kind != "carrier")
            throw new Exception("Scent debug protocol.");
        // Exercise the allocation-free inner loop with a full trail buffer.
        var candidates = Enumerable.Range(0, 4096).Select(i =>
            new Source(i % 128 - 64, i % 8, i / 128 - 16, 0, SourceKind.Trail, 40)).ToArray();
        int Scan()
        {
            var hits = 0;
            for (var j = 0; j < 100; j++)
                foreach (var source in candidates)
                    if (double.IsFinite(Rank(source, pos, hunter, true, .25, .1))) hits++;
            return hits;
        }
        Scan();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var hits = Scan();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        watch.Stop();
        if (hits == 0 || allocated > 1024) throw new Exception("Scent score allocation regression.");
        Console.WriteLine($"PERF 100 x 4096 scent scores: {watch.Elapsed.TotalMilliseconds:F2} ms, {allocated} bytes");
        CheckMovement();
        CheckThreats();
        CheckPigDefence();
        CheckHooks(butchering);
        CheckSources();
        CheckWorldTicks();
        Console.WriteLine("PASS independent trail, blood, prey, bait, scavenger, fire and navigation decisions");
    }

    private static void CheckThreats()
    {
        if (!LitTorch("torch-basic-lit-up") || !LitTorch("torchholder-brass-filled-north")
            || LitTorch("torch-basic-extinct-up") || LitTorch("torch-basic-burnedout-up")
            || LitTorch("torchholder-aged-empty-west") || LitTorch("lamp-lit-up") || LitTorch(null))
            throw new Exception("Invalid torch state.");
        static (double Radius, bool Probe) Fear(string species = "wolf", double courage = .6, double hunger = .55,
            int allies = 0, double learned = 0, bool waved = false, bool placed = false)
            => TorchResponse(species, ScentResponse.Aggressive, courage, hunger, allies, learned, waved, placed);
        var held = Fear();
        if (held.Probe || !Fear(hunger: 1).Probe || !Fear("hyena", allies: 2).Probe
            || Fear(hunger: .1, allies: 2).Probe || Fear(waved: true, allies: 2).Probe
            || Fear(waved: true).Radius <= held.Radius || Fear(placed: true).Radius >= held.Radius
            || Fear("bear").Radius >= held.Radius || Fear(courage: .1).Radius <= held.Radius
            || Fear(learned: 1).Radius >= held.Radius || Fear(learned: 1, waved: true).Radius <= held.Radius)
            throw new Exception("Torch response missing temperament, hunger, pack support, or wave.");
        if (Learned(0, 0, .08) <= 0 || Learned(1, 0, 1) != 1 || Learned(.5, 24, 0) >= .5
            || Learned(0, 72, 0) != 0 || Learned(0, 0, 72) >= .01)
            throw new Exception("Unobserved time must not grant familiarity.");
        Console.WriteLine("PASS torch variants, stand-off, cautious approach, pack support, wave, learning and decay");
        var spear = WeaponRisk(EnumTool.Spear);
        var alarm = ArmedRange(ScentResponse.Aggressive, false, spear, true, true, false, false, .3, 1);
        if (spear <= WeaponRisk(EnumTool.Knife) || WeaponRisk(EnumTool.Wrench) != 0 || alarm <= 0
            || ArmedRange(ScentResponse.Aggressive, false, spear, false, true, false, false, .3, 1) != 0
            || ArmedRange(ScentResponse.Aggressive, false, spear, true, false, false, false, .3, 1) != 0
            || alarm <= ArmedRange(ScentResponse.Aggressive, false, spear, true, true, false, false, .9, 1)
            || alarm >= ArmedRange(ScentResponse.Avoid, false, spear, true, true, false, false, .3, 1))
            throw new Exception("Weapon pressure ignores action or resolve.");
        Console.WriteLine("PASS weapon type, action, facing, species and courage");
    }

    private static void CheckHooks(string? path)
    {
        Assembly.Load("VSSurvivalMod");
        if (path != null) AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        var coordinator = typeof(ScentCoordinator);
        var instance = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(coordinator);
        try
        {
            AccessTools.Method(coordinator, "InstallSourceHooks").Invoke(instance, null);
            var hooks = Harmony.GetAllPatchedMethods().Where(m => Harmony.GetPatchInfo(m).Owners.Contains("vsslssmod.scent")).ToArray();
            if (!hooks.Any(m => m.Name == "ReceiveDamage" && m.DeclaringType == typeof(EntityAgent))
                || !hooks.Any(m => m.Name == "GetWalkSpeedMultiplier" && m.DeclaringType == typeof(EntityAgent))
                || !hooks.Any(m => m.Name == "Die") || !hooks.Any(m => m.Name == "igniteWithFuel")
                || path != null && hooks.Count(m => m.Name == "processItem") != 2)
                throw new Exception("Missing scent source hook.");
        }
        finally { new Harmony("vsslssmod.scent").UnpatchAll("vsslssmod.scent"); }
    }

    private static void CheckSources()
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> f) => (T)RoutingProxy.Make(typeof(T), f);
        var air = new Block { BlockId = 0 };
        var wall = new Block { BlockId = 1 };
        wall.SideSolid[BlockFacing.UP.Index] = true;
        var blocked = false;
        var blocks = Proxy<IBlockAccessor>((m, a) => m.Name == "GetBlock" && blocked && a![0] is BlockPos { X: 2 } ? wall : air);
        var world = Proxy<IServerWorldAccessor>((m, _) => m.Name == "get_BlockAccessor" ? blocks : null);
        var loader = Proxy<IModLoader>((_, _) => null);
        var server = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_ModLoader" => loader, _ => null });
        var scent = (ScentCoordinator)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ScentCoordinator));
        var sources = new List<Source>();
        AccessTools.Field(typeof(ScentCoordinator), "api").SetValue(scent, server);
        AccessTools.Field(typeof(ScentCoordinator), "sources").SetValue(scent, sources);
        AccessTools.Field(typeof(ScentCoordinator), "localSources").SetValue(scent, sources);
        var pit = new BlockEntityFirepit { Pos = new(3, 50, 0, 0), fuelBurnTime = 2 };
        var state = new Vintagestory.API.Datastructures.TreeAttribute();
        state.SetDouble("vsslssmod-scent-fuel", 1.4);
        ReadFuel(pit, state);
        var saved = new Vintagestory.API.Datastructures.TreeAttribute();
        WriteFuel(pit, saved);
        var restored = new BlockEntityFirepit { Pos = pit.Pos, fuelBurnTime = 1 };
        ReadFuel(restored, saved);
        scent.SampleBlock(restored);
        restored.fuelBurnTime = 0;
        scent.SampleBlock(restored);
        if (sources.Count != 1 || Math.Abs(sources[0].Range - 16.8) > .001)
            throw new Exception("Burning peat was lost on reload or continued after extinction.");
        sources.Clear();
        var player = new EntityPlayer();
        player.Pos.SetPos(.5, 50, .5);
        player.LocalEyePos.Set(0, 1.6, 0);
        var barrel = new BlockEntityBarrel { Pos = new BlockPos(4, 50, 0, 0) };
        void Sample(string code)
        {
            barrel.Inventory[0].Itemstack = new ItemStack(new Item { Code = new(code) });
            scent.SampleBlock(barrel);
        }
        Sample("game:dye-blue");
        if (scent.Exposure(player, false).Chemical != 0) throw new Exception("Dye exposure mismatch.");
        Sample("game:weaktanninportion");
        Sample("game:strongtanninportion");
        Sample("game:limewaterportion");
        if (sources.Count != 0) throw new Exception("Nonvolatile bath emitted fumes.");
        Sample("mod:rottenhide");
        Sample("mod:rottenhide");
        if (scent.Exposure(player, false).Chemical != 1) throw new Exception("Tannin stacked incorrectly.");
        blocked = true;
        if (scent.Exposure(player, false).Chemical != 0) throw new Exception("Gas crossed a wall.");
        sources.Clear();
        barrel.Sealed = true;
        Sample("game:rot");
        Sample("game:strongtanninportion");
        if (sources.Count != 0) throw new Exception("Sealed barrel leaked.");
        barrel.Sealed = false;
        Sample("game:rot");
        Sample("game:compost");
        if (sources.Count != 2 || sources[0].Range != 25 || sources[1].Range != 15) throw new Exception("Waste ranges lost.");
        var ground = new BlockEntityGroundStorage { Pos = barrel.Pos };
        ground.Inventory[0].Itemstack = new ItemStack(new Item { Code = new("game:fish-raw") });
        scent.SampleBlock(ground);
        if (IsBaitedTrap(ground)) throw new Exception("Ordinary ground storage labeled as trap.");
        if (sources[^1].Kind != SourceKind.Bait || sources[^1].Range != 30) throw new Exception("Ground bait missed.");
        Console.WriteLine("PASS barrel seals, walls, non-stacking fumes, rot, compost and ground storage");
    }

    private static void CheckAbsorbers(IWorldAccessor world, IPlayer player, IGameCalendar calendar)
    {
        const string key = "vsslssmodAbsorberExpires";
        // Use the shipped storage flags. A new Item defaults to General and hides asset regressions.
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../assets/vsslssmod/itemtypes/charcoal-odor-bag.json");
        using var definition = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var item = new Seraph.World.ItemOdorBag {
            Code = new("vsslssmod:charcoal-odor-bag"), ItemId = 312,
            MaxStackSize = definition.RootElement.GetProperty("maxstacksize").GetInt32(),
            StorageFlags = (EnumItemStorageFlags)definition.RootElement.GetProperty("storageFlags").GetInt32()
        };
        var api = RoutingProxy.Make(typeof(ICoreAPI), (m,_) => m.Name == "get_World" ? world : null);
        AccessTools.Field(typeof(CollectibleObject), "api").SetValue(item, api);
        var now = calendar.TotalHours;
        var month = calendar.DaysPerMonth * calendar.HoursPerDay;
        DummySlot Bags(int count, double? hours = null)
        {
            var stack = new ItemStack(item, count);
            if (hours.HasValue) stack.Attributes.SetDouble(key, now + hours.Value);
            return new DummySlot(stack);
        }
        var slots = new InventoryGeneric(3, "absorber-test", null) { Api = (ICoreAPI)api };
        var equipment = slots[0] = new ItemSlotBackpack(slots);
        var pack = slots[1] = new ItemSlotBagContent(slots, 0, 0, EnumItemStorageFlags.General);
        var chest = slots[2] = new ItemSlotSurvival(slots);
        var unused = Bags(64);
        if (equipment.CanHold(unused) || equipment.CanTakeFrom(unused) || unused.TryPutInto(world, equipment) != 0)
            throw new Exception("An odor absorber can occupy a backpack equipment slot.");
        // An absorber already equipped in an old save must remain removable.
        equipment.Itemstack = Bags(1, 12).Itemstack;
        if (!pack.CanHold(equipment) || equipment.TryPutInto(world, pack) != 1 || !equipment.Empty
            || !chest.CanHold(pack) || pack.TryPutInto(world, chest) != 1 || !pack.Empty
            || chest.Itemstack!.Attributes.GetDouble(key) != now + 12
            || unused.TryPutInto(world, pack, 64) != 64 || !unused.Empty || pack.Itemstack!.Attributes.HasAttribute(key))
            throw new Exception("Absorber transfer failed or changed its remaining time.");
        Console.WriteLine("PASS odor absorbers leave legacy equipment slots, fit bags and containers, and cannot be equipped");
        void Merge(ItemSlot a, ItemSlot b) => item.TryMergeStacks(new ItemStackMergeOperation(world,
            EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, b.StackSize) { SinkSlot = a, SourceSlot = b });
        var vacant = Bags(2);
        Merge(vacant, Bags(3));
        if (vacant.StackSize != 5 || vacant.Itemstack!.Attributes.HasAttribute(key)) throw new Exception("Unused timer started on merge.");
        var sink = Bags(63, 4);
        var source = Bags(3);
        Merge(sink, source);
        var expected = now + (63 * 4 + month) / 64d;
        if (sink.StackSize != 64 || source.StackSize != 2 || source.Itemstack!.Attributes.HasAttribute(key)
            || sink.Itemstack!.Attributes.GetDouble(key) != expected || sink.TakeOut(10).Attributes.GetDouble(key) != expected)
            throw new Exception("Time lost on partial merge or split.");
        var expired = Bags(2, -80);
        var fresh = Bags(1, 60);
        var recipe = new GridRecipe { Output = new CraftingRecipeIngredient { ResolvedItemStack = new ItemStack(item) } };
        bool Accept(ItemSlot slot) => Seraph.World.ItemOdorBag.CheckIngredients(player, recipe, [slot]);
        if (Accept(fresh) || Accept(source) || !Accept(expired) || !Accept(Bags(1,0))) throw new Exception("Refill eligibility.");
        Merge(expired, fresh);
        if (expired.StackSize != 3 || !fresh.Empty || expired.Itemstack!.Attributes.GetDouble(key) != now + 20
            || Accept(expired)) throw new Exception("Expired timer introduced debt or free refill.");
        source.Itemstack.Attributes.SetString("external", "different");
        if (item.GetMergableQuantity(expired.Itemstack,source.Itemstack,EnumMergePriority.AutoMerge) != 0)
            throw new Exception("Absorber merged foreign metadata.");
        Console.WriteLine("PASS spent-only refill, 64 bags, weighted time, partial transfer, split, foreign metadata");
    }

    private static void CheckWorldTicks()
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> f) => (T)RoutingProxy.Make(typeof(T), f);
        var hotbar = new InventoryGeneric(2, "hotbar-test", null);
        var pack = new InventoryGeneric(2, "backpack-test", null);
        var hand = new DummySlot();
        var inventory = Proxy<IPlayerInventoryManager>((m, a) => m.Name switch {
            "get_ActiveHotbarSlot" => hand,
            "GetHotbarInventory" => hotbar,
            "GetOwnInventory" when (string)a![0]! == Vintagestory.API.Config.GlobalConstants.backpackInvClassName => pack,
            _ => null });
        var entity = new EntityPlayer { Alive = true };
        entity.Pos.SetPos(100, 60, 100);
        var player = FixturePlayer.Make(entity, inventory);
        player.ConnectionState = EnumClientState.Playing;
        entity.WatchedAttributes.SetString("playerUID", player.PlayerUID);
        player.WorldData = Proxy<IWorldPlayerData>((m, _) => m.Name == "get_CurrentGameMode" ? EnumGameMode.Survival : null);
        IPlayer[] online = [player];
        long now = 0;
        double hours = 100;
        var calls = new List<string>();
        var calendar = Proxy<IGameCalendar>((m, _) => m.Name switch {
            "get_DaysPerMonth" => (object)9, "get_HoursPerDay" => 24f, _ => hours });
        var ready = true;
        var air = new Block { BlockId = 0 };
        Block? torch = null;
        var blocks = Proxy<IBlockAccessor>((m, args) => m.Name switch {
            "GetBlock" when torch != null && args![0] is BlockPos { X: 100, Y: 60, Z: 100 } => torch,
            "GetRainMapHeightAt" => (object)0, "GetBlock" => air, "GetWindSpeedAt" => new Vec3d(.5, 0, 0), _ => null });
        var entities = new System.Collections.Concurrent.ConcurrentDictionary<long, Entity>();
        var huntRandom = new Random(0);
        var world = Proxy<IServerWorldAccessor>((m, args) => m.Name switch {
            "get_Rand" => huntRandom,
            "PlaySoundAt" => LogSound((AssetLocation)args![0]!),
            "GetEntityById" => entities.GetValueOrDefault((long)args![0]!),
            "PlayerByUid" => player,
            "get_Calendar" => ready ? calendar : null, "get_BlockAccessor" => blocks, "get_LoadedEntities" => entities,
            "get_AllOnlinePlayers" => online, "get_ElapsedMilliseconds" => now, _ => null });
        object? LogSound(AssetLocation location) { calls.Add(location.Path); return null; }
        entity.World = world;
        CheckAbsorbers(world, player, calendar);
        byte[]? data = null;
        var save = Proxy<ISaveGame>((m, a) => {
            if (m.Name == "StoreData") data = (byte[])a![1]!;
            return m.Name == "GetData" ? data : null;
        });
        var manager = Proxy<IWorldManagerAPI>((m, _) => m.Name == "get_SaveGame" ? save : null);
        var loader = Proxy<IModLoader>((m, args) => m.Name == "IsModEnabled" ? (string)args![0]! == "downed" : null);
        Action<float>? sample = null;
        var events = Proxy<IServerEventAPI>((m, a) => {
            if (m.Name == "RegisterGameTickListener")
            {
                if ((int)a![1]! == 1000) sample = (Action<float>)a[0]!;
                return (long)(int)a[1]!;
            }
            return null;
        });
        var log = Proxy<ILogger>((_, args) => throw new Exception("Unexpected scent failure: " + args![0], (args[1] as object[])?[0] as Exception));
        var api = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_WorldManager" => manager, "get_Event" => events,
            "get_Logger" => log, "get_ModLoader" => loader, _ => null });
        static ItemStack ItemOf(string path) => new(new Item { Code = new(path) });
        static List<Source> Snapshot(ScentCoordinator coordinator)
            => (List<Source>)AccessTools.Field(typeof(ScentCoordinator), "sources").GetValue(coordinator)!;
        var playerHunters = new[] { "wolf-eurasian-adult-male", "bear-brown-adult-male", "hyena-spotted-adult-male" }
            .Select((code, i) => {
                var animal = new FixtureWolf { World = world, Code = new AssetLocation($"game:{code}"), Alive = true,
                    EntityId = 701 + i, State = EnumEntityState.Active };
                animal.Pos.SetPos(100 + i * 2, 60, 100);
                animal.Pos.Yaw = 0;
                entities[animal.EntityId] = animal;
                return animal;
            }).ToArray();
        using (var coordinator = new ScentCoordinator(api))
        {
            foreach (var predator in playerHunters)
            {
                var tasks = predator.GetBehavior<EntityBehaviorTaskAI>()!.TaskManager;
                IAiTask Targeted<T>(Entity victim) where T : AiTaskBaseTargetable
                {
                    var task = (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
                    AccessTools.Field(typeof(T), "targetEntity").SetValue(task, victim);
                    tasks.AllTasks.Add(task);
                    return task;
                }
                var seek = Targeted<AiTaskSeekEntity>(entity);
                var melee = Targeted<AiTaskMeleeAttack>(entity);
                var flee = Targeted<AiTaskFleeEntity>(entity);
                var gate = AccessTools.Method(typeof(AiTaskManager), "ShouldExecuteTask");
                bool Allowed(IAiTask task) => (bool)gate.Invoke(tasks, [task])!;
                if (!Allowed(flee)) throw new Exception("An unprovoked predator was denied its native flee task.");
                var hit = new DamageSource { Source = EnumDamageSource.Player, Type = EnumDamageType.SlashingAttack,
                    SourceEntity = entity, CauseEntity = entity };
                predator.WatchedAttributes.SetDouble("vsslssmodFatigue", .99);
                predator.WatchedAttributes.SetDouble("vsslssmodLastBite", hours);
                AccessTools.Method(typeof(ScentCoordinator), "UpdateFatigue").Invoke(coordinator, [predator, now / 1000d]);
                coordinator.ReactToAnimalDamage(predator, hit);
                if (Allowed(flee) || !Allowed(seek) || !Allowed(melee))
                    throw new Exception($"Direct player attack did not keep the native {predator.Code} AI on attack instead of flee.");
                var attacker = predator == playerHunters[0] ? playerHunters[1] : playerHunters[0];
                var defend = Targeted<AiTaskMeleeAttack>(attacker);
                var retreat = Targeted<AiTaskFleeEntity>(attacker);
                coordinator.ReactToAnimalDamage(predator, new DamageSource { Source = EnumDamageSource.Entity,
                    Type = EnumDamageType.SlashingAttack, CauseEntity = attacker, SourceEntity = attacker });
                if (!Allowed(defend) || Allowed(retreat) || Allowed(seek) || Allowed(melee))
                    throw new Exception("An exhausted predator ignored the new attacker or stayed on an unrelated target.");
                now += 6100;
                if (!Allowed(retreat) || predator.WatchedAttributes.GetDouble("vsslssmodFatigue") != .99)
                    throw new Exception("Retaliation remained forced or erased the animal's fatigue.");
                predator.WatchedAttributes.RemoveAttribute("vsslssmodFatigue");
                predator.WatchedAttributes.RemoveAttribute("vsslssmodLastBite");
                AccessTools.Method(typeof(ScentCoordinator), "UpdateFatigue").Invoke(coordinator, [predator, now / 1000d]);
            }
            Console.WriteLine("PASS exhausted wolf, bear and hyena prioritize their attacker for six seconds without clearing fatigue");
            var wolf = playerHunters[0];
            var type = typeof(ScentCoordinator);
            void AssessWolf()
            {
                AccessTools.Method(type, "PrepareHazards").Invoke(coordinator, null);
                AccessTools.Method(type, "ReadHumans").Invoke(coordinator, [now / 1000d]);
                AccessTools.Method(type, "Assess").Invoke(coordinator, [wolf, now / 1000d, Array.Empty<Source>()]);
            }
            bool AllowedStrike(bool impact) => (bool)AccessTools.Method(type, "PermitAttack")
                .Invoke(coordinator, [wolf, entity, now / 1000d, false, impact])!;
            entity.Pos.SetPos(100.5, 60, 100.5);
            entity.WatchedAttributes.SetBool("isBleeding", true);
            foreach (var held in new[] { false, true })
            {
                now += 20000;
                if (held) hand.Itemstack = ItemOf("game:torch-basic-lit-up");
                else torch = new Block { Code = new("game:torch-basic-lit-up") };
                // The wolf has just run out past the deterrence radius. An active
                // damage reaction must not send it straight back through the ring.
                wolf.Pos.SetPos(100.5, 60, 111.5);
                entities[entity.EntityId] = entity;
                coordinator.ReactToAnimalDamage(wolf, new DamageSource { Source = EnumDamageSource.Player,
                    Type = EnumDamageType.SlashingAttack, SourceEntity = entity, CauseEntity = entity });
                var minds = (System.Collections.IDictionary)AccessTools.Field(type, "minds").GetValue(coordinator)!;
                var mind = minds[wolf.EntityId]!;
                object[] reaction = [wolf, mind, (ScentResponse.Aggressive, true), now / 1000d, 1];
                AccessTools.Method(type, "TryReaction").Invoke(coordinator, reaction);
                if ((int)reaction[4] != 1 || (string)AccessTools.Field(mind.GetType(), "State").GetValue(mind)! != "Watch")
                    throw new Exception("A counterattack repathed through the torch ring.");
                entities.TryRemove(entity.EntityId, out _);
                wolf.Pos.SetPos(100.5, 60, 102.65);
                AssessWolf();
                if (AllowedStrike(true)) throw new Exception("Bleeding bypassed the outer torch ring.");
                wolf.Pos.Z = 101.6;
                Snapshot(coordinator).Add(new Source(100.5, 60, 100.5, 0, SourceKind.Fire, 6));
                AssessWolf();
                if (AllowedStrike(true)) throw new Exception("A torch counterattack bypassed firepit protection.");
                Snapshot(coordinator).Clear();
                AssessWolf();
                if (!AllowedStrike(false)) throw new Exception("A close predator could not select melee.");
                now += 1900;
                AssessWolf();
                if (!AllowedStrike(false) || !AllowedStrike(true) || AllowedStrike(true))
                    throw new Exception($"Torch must allow exactly one impact even on a dodge (held={held}).");
                now += 100;
                AssessWolf();
                if (AllowedStrike(true)) throw new Exception("A second sample rearmed the spent counterattack.");
                now += 3000;
                AssessWolf();
                if (AllowedStrike(false) || !(bool)AccessTools.Method(type, "Alarmed").Invoke(coordinator, [wolf.EntityId, now / 1000d])!)
                    throw new Exception("A normal chase replaced torch avoidance after the counterattack.");
                for (var elapsed = 0; elapsed < 16; elapsed++)
                {
                    now += 1000;
                    AssessWolf();
                    if (AllowedStrike(true)) throw new Exception("Staying in the torch ring rearmed the counterattack.");
                }
                hand.Itemstack = null;
                torch = null;
                AssessWolf();
                if (!AllowedStrike(true)) throw new Exception("Torch cooldown blocked unprotected players.");
            }
            Console.WriteLine("PASS held and placed torches allow one impact, then deter pursuit of a bleeding player");
            now = 0;
            entity.WatchedAttributes.RemoveAttribute("isBleeding");
            entity.Pos.SetPos(100, 60, 100);
            wolf.Pos.SetPos(100, 60, 100);
            var absorber = new ItemStack(new Seraph.World.ItemOdorBag { Code = new("vsslssmod:charcoal-odor-bag") });
            var contents = new[] { ItemOf("game:redmeat-raw"), absorber };
            if (Math.Abs(coordinator.NestedRange(contents, null) - 2.8) > .001) throw new Exception("Missing adsorption");
            hours += 9 * 24;
            if (coordinator.NestedRange(contents, null) != 8) throw new Exception("Calendar expiry");
            pack.Api = api;
            pack[0] = new ItemSlotBagContent(pack, 0, 0, EnumItemStorageFlags.General) { Itemstack = ItemOf("game:redmeat-raw") };
            pack[1] = new ItemSlotBagContent(pack, 0, 1, EnumItemStorageFlags.General) {
                Itemstack = new ItemStack(new Seraph.World.ItemOdorBag { Code = new("vsslssmod:charcoal-odor-bag") }) };
            sample!(1);
            if (Math.Abs(Snapshot(coordinator).Single().Range - 9.8) > .001) throw new Exception("Equipped bag not isolated");
            ((ItemSlotBagContent)pack[1]).BagIndex = 1;
            hotbar[0].Itemstack = ItemOf("game:powder-charcoal");
            pack[0].Itemstack = ItemOf("game:redmeat-raw");
            sample!(1);
            if (Math.Abs(Snapshot(coordinator).Single().Range - 28) > .001) throw new Exception("Hotbar charcoal changed backpack scent.");
            hotbar[1].Itemstack = ItemOf("game:fish-raw");
            ScentDebugFrame? received = null;
            var channel = Proxy<IServerNetworkChannel>((m, args) =>
            {
                if (m.Name == "SendPacket" && args![0] is ScentDebugFrame packet)
                    received = ProtoBuf.Serializer.DeepClone(packet);
                return null;
            });
            player.Administrator = true;
            coordinator.SetDebug(player, "trails", channel);
            entity.Pos.X += 5;
            now = 9999;
            sample(1);
            if (Snapshot(coordinator).Count != 1 || Snapshot(coordinator)[0].Range != 30) throw new Exception("Worst exposed range.");
            if (received is not { Markers.Length: 1, Status.Length: > 0 }
                || !received.Markers[0].Self || received.Markers[0].Previous != 0)
                throw new Exception("Missing first sampling interval.");
            now = 10000;
            sample(1);
            if (received.Markers.Length != 2 || received.Markers[0].Kind != "trail"
                || received.Markers[1].Kind != "carrier" || received.Markers.Any(marker => marker.Previous != 0))
                throw new Exception("Missing real trail on debug channel.");
            CheckTrailDraw(received, entity);
            coordinator.SetDebug(player, "off", channel);
            if (received.Markers.Length != 0 || received.Status.Length != 0) throw new Exception("Debug frame not cleared.");
            coordinator.RecordBlood(new(91, 60, 100, 0), player.PlayerUID);
            online = [];
            sample(1);
            if (Snapshot(coordinator).Count != 2 || coordinator.HasScent(player)) throw new Exception("Offline scent source mismatch.");
        }
        ready = false;
        using var restored = new ScentCoordinator(api);
        ready = true;
        sample!(1);
        var points = Snapshot(restored);
        if (points.Count != 2 || !points.Any(s => s.Kind == SourceKind.Trail && s.Range == 30 && s.X == 105)
            || !points.Any(s => s.Kind == SourceKind.Blood && s.Range == 30)) throw new Exception("Lost offline scent after reload.");
        restored.WashBlood(new(91, 59, 100, 1));
        sample(1);
        if (points.Count != 2) throw new Exception("Cross-dimensional wash.");
        restored.WashBlood(new(91, 59, 100, 0));
        sample(1);
        if (points.Count != 1 || points[0].Kind != SourceKind.Trail) throw new Exception("Blood wash did not preserve trail.");
        hours += 3;
        sample(1);
        if (points.Count != 0) throw new Exception("Expired scent was retained.");
        var raw = ItemOf("game:redmeat-raw");
        raw.StackSize = 2;
        var drop = new EntityItem { World = world, Alive = true, EntityId = 90, OnGround = true, Itemstack = raw };
        drop.Pos.SetPos(10, 60, 10);
        entities[90] = drop;
        foreach (var id in new long[] { 91, 92 })
        {
            var wolf = new FixtureWolf { World = world, Code = new("other:wolf-adult"), Alive = true, EntityId = id,
                State = EnumEntityState.Active };
            wolf.Pos.SetPos(11, 60, 10);
            entities[id] = wolf;
        }
        using (var live = new ScentCoordinator(api))
        {
            sample!(1);
            if (raw.StackSize != 1) throw new Exception("Two wolves must compete for one bite.");
            now += 2500;
            sample(1);
            if (drop.Alive) throw new Exception("The second wolf failed to eat the last bite.");
            var fed = entities.Values.Count(e => e.WatchedAttributes.HasAttribute("vsslssmodLastBite"));
            if (fed != 2) throw new Exception("Fed animals monopolized the bait.");
            hours += 4;
            now += 10000;
            drop.Alive = true;
            drop.Pos.SetPos(15, 60, 10);
            sample(1);
            if (entities[91].Pos.HeadPitch >= 0 || entities[92].Pos.HeadPitch >= 0)
                throw new Exception("Wolves did not lower heads for bait.");
            drop.Alive = false;
            entities[91].WatchedAttributes.SetBool("tamed", true);
            entities[92].WatchedAttributes.SetBool("tamed", true);
            now += 1000;
            sample(1);
            if (Snapshot(live).Any(s => s.Kind == SourceKind.Bait))
                throw new Exception("Consumed meat still attracts animals before despawn.");
            if (entities[91].Pos.HeadPitch != 0 || entities[92].Pos.HeadPitch != 0)
                throw new Exception("A borrowed head pose leaked into another AI.");
            online = [player];
            entity.Pos.SetPos(16, 60, 10);
            foreach (var id in new long[] { 91, 92 }) entities[id].WatchedAttributes.SetBool("tamed", false);
            now += 10000;
            sample(1);
            if (entities[91].Pos.HeadPitch <= 0 || entities[92].Pos.HeadPitch <= 0)
                throw new Exception("Wolves did not raise heads for a carrier.");
        }
        Console.WriteLine("PASS two external-AI wolves compete, consume actual portions and stop at satiation");
        entities.Clear();
        var hunter = new FixtureWolf { World = world, Code = new("game:wolf-eurasian-adult-male"),
            Alive = true, EntityId = 101, State = EnumEntityState.Active };
        hunter.Pos.SetPos(10,60,10);
        var anims = new Dictionary<string, AnimationMetaData>();
        hunter.AnimManager = Proxy<IAnimationManager>((m,args) => m.Name switch {
            "get_ActiveAnimationsByAnimCode" => anims,
            "IsAnimationActive" => ((string[])args![0]!).Any(anims.ContainsKey),
            "StartAnimation" when args![0] is AnimationMetaData clip => anims.TryAdd(clip.Animation, clip),
            "StopAnimation" => anims.Remove((string)args![0]!), _ => null });
        var reserves = new Vintagestory.API.Datastructures.TreeAttribute();
        hunter.WatchedAttributes["hunger"] = reserves;
        reserves.SetFloat("saturation", 30);
        if (Appetite(hunter,hours) != 1 || PortionFill(6,1) <= PortionFill(76,1)
            || PortionFill(76,1) <= PortionFill(505,1)) throw new Exception("Animal mass or breeding portions confused with hunger.");
        reserves.SetFloat("maxsaturation", 500);
        reserves.SetFloat("currentsaturation", 300);
        if (Math.Abs(Appetite(hunter,hours) - .4) > .001) throw new Exception("Native hunger ignored.");
        online = [];
        entities[101] = hunter;
        drop.Alive = true;
        drop.Pos.SetPos(11,60,10);
        raw.StackSize = 4;
        entities[90] = drop;
        using (var meals = new ScentCoordinator(api))
        {
            var activeTasks = hunter.GetBehavior<EntityBehaviorTaskAI>()!.TaskManager.ActiveTasksBySlot;
            var flee = (AiTaskFleeEntity)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(AiTaskFleeEntity));
            activeTasks[0] = flee;
            var run = new AnimationMetaData { Animation = "run", Code = "run" }.Init();
            anims["run"] = run;
            AccessTools.Method(typeof(ScentCoordinator), "WatchStride").Invoke(meals, [hunter, 2d]);
            var check = AccessTools.Method(typeof(ScentCoordinator), "CheckStrides");
            check.Invoke(meals, [2.4]);
            if (anims.ContainsKey("run") || activeTasks[0] != flee) throw new Exception("Pinned escape kept running or lost its task.");
            anims["run"] = run;
            check.Invoke(meals, [2.5]);
            if (anims.ContainsKey("run")) throw new Exception("A restarted clip bypassed the stationary guard.");
            hunter.Pos.X += .2;
            check.Invoke(meals, [2.6]);
            if (!anims.ContainsKey("run")) throw new Exception("Moving animal failed to resume its stride.");
            hunter.Pos.X -= .2;
            activeTasks[0] = null;
            anims.Clear();
            if (ScentHeading(.1f, -.05, -.1) != .1f || ScentHeading(0, .04, 3) != 0
                || Math.Abs(ScentHeading(0, 2, 0) - .18) > .001 || ScentHeading(3, -1, -3) <= 3)
                throw new Exception("Scent orientation jittered at close range, snapped, or took the long turn.");
            var guardWolf = new EntityAgent { HerdId = 83, Code = new("game:wolf-eurasian-adult-male") };
            var firstPlayer = new EntityPlayer { EntityId = 401 };
            var secondPlayer = new EntityPlayer { EntityId = 402 };

            now += 1000;
            sample!(1);
            if (!anims.ContainsKey("eat") || calls.Count != 1 || calls[0] != "sounds/creature/animal-eat1"
                || raw.StackSize != 3 || Appetite(hunter,hours) > .15 || reserves.GetFloat("saturation") != 30)
                throw new Exception("Missing meal, sound, or incorrect hunger credit.");
            now += 1000;
            sample(1);
            if (!anims.ContainsKey("eat")) throw new Exception("Meal interrupted by the next sample.");
            var ordinary = (AiTaskSeekEntity)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(AiTaskSeekEntity));
            var rabbit = new FixtureWolf { World = world, Code = new("game:hare-european-adult-male"),
                State = EnumEntityState.Active, EntityId = 901, Alive = true };
            rabbit.Pos.SetPos(22, 60, 10);
            AccessTools.Field(typeof(AiTaskSeekEntity), "targetEntity").SetValue(ordinary, rabbit);
            var tasks = hunter.GetBehavior<EntityBehaviorTaskAI>()!.TaskManager;
            bool CanHunt() => (bool)AccessTools.Method(typeof(AiTaskManager),"ShouldExecuteTask").Invoke(tasks,[ordinary])!;
            now += 9000;
            sample(1);
            if (anims.Count != 0 || raw.StackSize != 3 || CanHunt()) throw new Exception("Full predator ignored its low long-range hunt chance.");
            reserves.SetFloat("currentsaturation", 10);
            if (!CanHunt()) throw new Exception("Hungry wolf did not resume hunting.");
            hunter.WatchedAttributes.RemoveAttribute("hunger");
            if (Appetite(hunter,hours) >= Appetite(hunter,hours+2) || Appetite(hunter,hours+6) != 1)
                throw new Exception("Stored meal did not decay with the calendar.");
            hunter.WatchedAttributes.SetDouble("lastMealEatenTotalHours", hours+7);
            if (Appetite(hunter,hours+7) != 0) throw new Exception("Stock feeding not recognized.");
        }
        entities.Remove(90, out _);
        online = [player];
        hunter.WatchedAttributes.RemoveAttribute("vsslssmodLastBite");
        hunter.WatchedAttributes.RemoveAttribute("lastMealEatenTotalHours");
        entity.Pos.SetPos(12,60,10);
        entity.WatchedAttributes.SetBool("downed", true);
        calls.Clear();
        var second = new FixtureWolf { World = world, Code = hunter.Code, Alive = true, EntityId = 102, State = EnumEntityState.Active };
        second.Pos.SetPos(13,60,10);
        second.AnimManager = hunter.AnimManager;
        entities[102] = second;
        using (var falls = new ScentCoordinator(api))
        {
            now += 1000;
            sample!(1);
            var visitor = hunter.Pos.HeadPitch < 0 ? hunter : second;
            if (!anims.ContainsKey("sniff") || calls.Count != 1 || calls[0] != "sounds/creature/wolf/growl1"
                || Snapshot(falls).Single().Kind != SourceKind.Downed || visitor.Pos.HeadPitch >= 0)
                throw new Exception("Missing downed investigation.");
            now += 2200;
            sample(1);
            if (visitor.Pos.HeadPitch <= 0 || calls.Count != 1 || Appetite(visitor,hours) != 1)
                throw new Exception("Downed player treated as food or repeated audio.");
            entity.WatchedAttributes.SetBool("dragged", true);
            now += 1000;
            sample(1);
            if (visitor.Pos.HeadPitch != 0 || anims.Count != 0 || Snapshot(falls).Count != 0)
                throw new Exception("Dragging did not end investigation.");
            entity.WatchedAttributes.SetBool("dragged", false);
            now += 14000;
            sample(1);
            if (Snapshot(falls).Count != 0 || calls.Count != 1) throw new Exception("Repeated inspection.");
            entities.Remove(102, out _);
            entity.WatchedAttributes.SetBool("downed", false);
            now += 1000;
            sample(1);
            if (Snapshot(falls).Single().Kind != SourceKind.Carrier) throw new Exception("Revival did not clear investigation.");
        }
        Console.WriteLine("PASS downed approach, sniff, growl, watch, rescue, no repeated feeding and recovery");
        Console.WriteLine("PASS native reserves, breeding isolation, meal size, animation, sound, hunt inhibition and recovery");
        entities.Clear();
        online = [player];
        var pig = new FixtureWolf { World = world, Code = new("game:pig-eurasian-adult-female"),
            Alive = true, EntityId = 201, State = EnumEntityState.Active };
        pig.Pos.SetPos(5, 60, 10);
        entities[201] = pig;
        using (var curiosity = new ScentCoordinator(api))
        {
            sample!(1);
            if (pig.Pos.HeadPitch <= 0) throw new Exception("Pig did not notice carrier.");
            var pigGuards = (Dictionary<long, PigDefence>)AccessTools.Field(typeof(ScentCoordinator),
                "pigManagers").GetValue(curiosity)!;
            var attack = (AiTaskSeekEntity)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(AiTaskSeekEntity));
            AccessTools.Field(typeof(AiTaskSeekEntity), "targetEntity").SetValue(attack, entity);
            var pigGuard = pigGuards[pig.EntityId];
            var hit = AccessTools.Method(typeof(ScentCoordinator), "PigHurt");
            var injury = new DamageSource { CauseEntity = entity, Type = EnumDamageType.PiercingAttack };
            entity.Pos.X = 10;
            hit.Invoke(null, [pig, injury, false]);
            injury.TicksPerDuration = 3;
            hit.Invoke(null, [pig, injury, true]);
            if (pigGuard.Allow(attack)) throw new Exception("Rejected damage or a DoT triggered retaliation.");
            injury.TicksPerDuration = 1;
            hit.Invoke(null, [pig, injury, true]);
            if (!pigGuard.Allow(attack)) throw new Exception("Accepted direct hit did not allow defence.");
            now += 1000;
            sample(1);
            online = [];
            now += 1000;
            sample(1);
            if (pig.Pos.HeadPitch != 0 || ((System.Collections.IDictionary)AccessTools.Field(typeof(ScentCoordinator),
                "moves").GetValue(curiosity)!).Count != 0) throw new Exception("Pig followed a player scent.");
        }
        online = [];
        entities.Clear();
        for (long id = 1; id <= 161; id++)
            entities[id] = new FixtureWolf { World = world, Code = new("other:wolf-adult"), Alive = true,
                EntityId = id, State = EnumEntityState.Active };
        using (var herd = new ScentCoordinator(api))
        {
            var minds = (System.Collections.IDictionary)AccessTools.Field(typeof(ScentCoordinator), "minds").GetValue(herd)!;
            sample!(1);
            if (minds.Count != 160) throw new Exception("Wildlife budget exceeded or underused.");
            now += 1000;
            sample(1);
            if (minds.Count != 161) throw new Exception("Last animal starved by rotating cursor.");
        }
        Console.WriteLine("PASS bounded wildlife scheduling resumes at the next unprocessed animal");
        Console.WriteLine("PASS server sampling, exposed range, 10-second interval, offline blood and trail reload, expiry");
    }

    private static void CheckTrailDraw(ScentDebugFrame packet, EntityPlayer player)
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> f) => (T)RoutingProxy.Make(typeof(T), f);
        var cone = Seraph.Client.ScentDebugRenderer.BuildConeMeshData(16, .56);
        var emptyBatch = Seraph.Client.ScentDebugRenderer.BuildConeBatchData([]);
        var oneConeBatch = Seraph.Client.ScentDebugRenderer.BuildConeBatchData([
            new Seraph.Client.ScentDebugRenderer.ConeGeometry(3, 2, 1, 1, 0, 0, 10, .5)]);
        var worldCone = Seraph.Client.ScentDebugRenderer.BuildConeMeshData(10, .6, 180, 70, -45, 1, 0);
        var eagleVision = ScentCoordinator.VisionFor(new AssetLocation("game:eagle-golden"));
        var owlVision = ScentCoordinator.VisionFor(new AssetLocation("game:owl-great"));
        var foxVision = ScentCoordinator.VisionFor(new AssetLocation("game:fox-eurasian"));
        var deerVision = ScentCoordinator.VisionFor(new AssetLocation("game:deer-red"));
        var pigVision = ScentCoordinator.VisionFor(new AssetLocation("game:pig-eurasian-adult-female"));
        var rabbitVision = ScentCoordinator.VisionFor(new AssetLocation("game:hare-baby"));
        var chickenVision = ScentCoordinator.VisionFor(new AssetLocation("game:chicken-adult"));
        var genericVision = ScentCoordinator.VisionFor(new AssetLocation("other:unknown-wildlife"));
        var cameraRelative = Seraph.Client.ScentDebugRenderer.CameraRelative(new Vec3d(180, 70, -45), new Vec3d(100, 64, -40));
        var bodyFacing = Seraph.Client.ScentDebugRenderer.ViewDirection(0, 0, 0);
        var turnedHead = Seraph.Client.ScentDebugRenderer.ViewDirection(0, Math.PI / 2, 0);
        var raisedHead = Seraph.Client.ScentDebugRenderer.ViewDirection(0, 0, Math.PI / 4);
        if (cone.GetMode() != EnumDrawMode.Triangles || cone.VerticesCount != 72
            || !cone.Rgba.AsSpan(0, 4).SequenceEqual(new byte[] { 255, 244, 188, 40 })
            || emptyBatch.VerticesCount != 270 || oneConeBatch.VerticesCount != emptyBatch.VerticesCount
            || oneConeBatch.IndicesCount != emptyBatch.IndicesCount || oneConeBatch.IndicesCount != 270
            || oneConeBatch.xyz[0] != 3 || oneConeBatch.Rgba[3] != 40
            || oneConeBatch.Rgba[54 * 4 + 3] != 0
            || worldCone.xyz[0] != 180 || worldCone.xyz[1] != 70 || worldCone.xyz[2] != -45
            || cameraRelative != (80, 6, -5)
            || eagleVision.Range <= owlVision.Range || foxVision.Range == deerVision.Range
            || foxVision.HalfAngle >= deerVision.HalfAngle
            || new[] { eagleVision, owlVision, foxVision, deerVision, pigVision, rabbitVision, chickenVision, genericVision }
                .Any(vision => vision.Range is < 5 or > 12 || vision.HalfAngle is < .30 or > .50)
            || ScentCoordinator.VisionRangeFor(8, false) != 8
            || Math.Abs(ScentCoordinator.VisionRangeFor(8, true) - 8.4) > .000001
            || ScentCoordinator.VisionRangeFor(12, true) != 12
            || ScentCoordinator.VisionRangeFor(15, true) != 12
            || pigVision.Range >= 7 || rabbitVision.Range >= 6 || chickenVision.Range >= 7
            || Math.Abs(bodyFacing.Z - 1) > .00001 || Math.Abs(bodyFacing.X) > .00001
            || Math.Abs(turnedHead.X - 1) > .00001 || Math.Abs(turnedHead.Z) > .00001
            || Math.Abs(raisedHead.Y - Math.Sqrt(.5)) > .00001
            || Seraph.Client.ScentDebugRenderer.MarkerHalfSize("trail", 2) != 14
            || Seraph.Client.ScentDebugRenderer.MarkerHalfSize("den", 2) != 20
            || Seraph.Client.ScentDebugRenderer.ShouldDrawAnimalPanel("", "Wolf status") == false
            || Seraph.Client.ScentDebugRenderer.ShouldDrawAnimalPanel("vision-link", "vision-blocked")
            || Seraph.Client.ScentDebugRenderer.ShouldDrawAnimalPanel("vision-static", "")
            || Seraph.Client.ScentDebugRenderer.ShouldDrawAnimalPanel("", " "))
            throw new Exception("Wildlife vision funnel lost its translucent pale-yellow 3D surface.");
        var projection = Mat4d.Perspective(new double[16], Math.PI / 2, 16d/9, .05, 200);
        // Look back along -X with the present position at the eye and the first
        // marker five blocks away. The segment ending at the viewer must be clipped.
        double[] view = [0,0,1,0, 0,1,0,0, -1,0,0,0, 100,-61.6,-105,1];
        var nodeMarkers = 0; var worldLines = 0; var pushes = 0;
        var shader = Proxy<IShaderProgram>((_, _) => null);
        var render = Proxy<IRenderAPI>((m, args) =>
        {
            if (m.Name == "GlPushMatrix") pushes++;
            if (m.Name == "GlPopMatrix") pushes--;
            if (m.Name == "RenderRectangle") nodeMarkers++;
            if (m.Name == "RenderLine") worldLines++;
            return m.Name switch {
                "get_PerspectiveProjectionMat" => projection, "get_PerspectiveViewMat" => view,
                "get_FrameWidth" => 1280, "get_FrameHeight" => 720, "get_CurrentActiveShader" or "GetEngineShader" => shader, _ => null };
        });
        var client = FixtureClientPlayer.Make(player);
        var world = Proxy<IClientWorldAccessor>((m, _) => m.Name switch {
            "get_Player" => client,
            _ => 100L
        });
        var input = Proxy<IInputAPI>((m, _) => m.Name == "get_MouseGrabbed");
        var events = Proxy<IClientEventAPI>((_, _) => null);
        var api = Proxy<ICoreClientAPI>((m, _) => m.Name switch {
            "get_Render" => render, "get_World" => world, "get_Input" => input, "get_Event" => events, _ => null });
        using var renderer = new Seraph.Client.ScentDebugRenderer(api);
        renderer.Update(new ScentDebugFrame { Markers = packet.Markers });
        renderer.OnRenderFrame(.016f, EnumRenderStage.Opaque);
        renderer.OnRenderFrame(.016f, EnumRenderStage.Ortho);
        if (worldLines != 0 || pushes != 0)
            throw new Exception("Removed trail-line rendering returned or source-marker rendering failed.");
        var dense = new ScentMarker[96];
        dense[0] = packet.Markers[0];
        for (int i = 1; i < dense.Length; i++)
            dense[i] = new ScentMarker { X = packet.Markers[^1].X, Y = packet.Markers[^1].Y, Z = packet.Markers[^1].Z,
                Previous = 1, Color = packet.Markers[^1].Color, Kind = "trail" };
        renderer.Update(new ScentDebugFrame { Markers = dense });
        var prior = nodeMarkers;
        renderer.OnRenderFrame(.016f, EnumRenderStage.Ortho);
        if (worldLines != 0 || pushes != 0)
            throw new Exception("Source markers failed or removed trail-line rendering returned.");
        Console.WriteLine("PASS server scent source nodes, animal overlay drawing and removed trail-line render hooks");
    }

    private static void CheckHunting()
    {
        var near = new Source(6, 0, 0, 0, SourceKind.LivePrey, 18, ItemId: 17);
        if (!double.IsFinite(Rank(near, new(), ScentResponse.Aggressive, true, 1, 0, appetite: 0, liveHunter: true))
            || double.IsFinite(Rank(near with { Kind = SourceKind.Bait }, new(), ScentResponse.Aggressive, true, 0, 0, appetite: 0))
            || HuntChance(1, 0, 400) != 1 || HuntChance(double.NaN, 0, 4) != 0)
            throw new Exception("Nearby prey or satiety was handled as ordinary bait.");
        var random = new Random(36);
        foreach (var (hunger, fatigue) in new[] { (0d, 0d), (1d, .99), (0d, 1d) })
        {
            var nearChance = HuntChance(hunger, fatigue, 36);
            var farChance = HuntChance(hunger, fatigue, 144);
            int close = 0, far = 0;
            for (int i = 0; i < 10000; i++)
            {
                var window = new HuntWindow();
                var distant = window.Allows(1, 17, farChance, false, random);
                if (distant) far++;
                if (window.Allows(2, 18, farChance, false, random) != distant)
                    throw new Exception("Adding a prey animal rerolled hunting intent.");
                if (!window.Allows(3, 17, nearChance, true, random)) continue;
                close++;
                if (!window.Allows(6, 17, farChance, true, random) || window.Allows(6, 18, farChance, false, random) != distant)
                    throw new Exception("The pursuit lost its target or granted pursuit of another animal.");
            }
            if (far <= 0 || close <= far || close >= 10000 || Math.Abs(close / 10000d - nearChance) > .02
                || Math.Abs(far / 10000d - farChance) > .02)
                throw new Exception("Hunt chance did not scale with distance, appetite or fatigue.");
            Console.WriteLine($"PASS hunt choices over 10000 encounters: appetite={hunger} fatigue={fatigue} 6 blocks={close} 12 blocks={far}");
        }
    }

    private sealed class FixtureWolf : EntityAgent
    {
        private EntityBehaviorTaskAI? tasks;
        public override T? GetBehavior<T>() where T : class
        {
            if (typeof(T) != typeof(EntityBehaviorTaskAI)) return null;
            tasks ??= new EntityBehaviorTaskAI(this) { PathTraverser = (Vintagestory.Essentials.WaypointsTraverser)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Vintagestory.Essentials.WaypointsTraverser)) };
            return tasks as T;
        }
    }

    private static void CheckPigDefence()
    {
        long now = 1000;
        var piglet = new EntityAgent { Alive = true, Code = new("game:pig-eurasian-baby-female"), HerdId = 7 };
        var clock = (IGameCalendar)RoutingProxy.Make(typeof(IGameCalendar), (m, _) => 10d);
        var profiler = new FrameProfilerUtil("pig");
        var random = new Random(1);
        var world = (IServerWorldAccessor)RoutingProxy.Make(typeof(IServerWorldAccessor), (m, args) => m.Name switch
        {
            "get_ElapsedMilliseconds" => now, "get_FrameProfiler" => profiler, "get_Calendar" => clock, "get_Rand" => random,
            "GetNearestEntity" => ((ActionConsumable<Entity>)args![3]!)(piglet) ? piglet : null,
            _ => null
        });
        var pig = new FixtureWolf { Code = new("game:pig-eurasian-adult-female"), HerdId = 9, Alive = true, World = world };
        var player = new EntityPlayer { EntityId = 501, Alive = true, World = world };
        var other = new EntityPlayer { EntityId = 502, Alive = true, World = world };
        var ai = pig.GetBehavior<EntityBehaviorTaskAI>()!;
        var manager = ai.TaskManager;
        var path = ai.PathTraverser!;
        AccessTools.Field(path.GetType(), "entity").SetValue(path, pig);
        T Task<T>(float priority, string? state = null) where T : AiTaskBaseTargetable
        {
            var task = (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
            task.Priority = priority;
            task.WhenInEmotionStates = state == null ? null : [state];
            AccessTools.Field(typeof(T), "entity").SetValue(task, pig);
            AccessTools.Field(typeof(T), "world").SetValue(task, world);
            AccessTools.Field(typeof(T), "pathTraverser").SetValue(task, path);
            AccessTools.Field(typeof(T), "targetEntity").SetValue(task, player);
            manager.AllTasks.Add(task);
            return task;
        }
        var ordinary = Task<AiTaskSeekEntity>(1.44f);
        var defend = Task<AiTaskSeekEntity>(1.5f, "aggressivearoundentities");
        var retaliate = Task<AiTaskSeekEntity>(1.5f, "aggressiveondamage");
        var melee = Task<AiTaskMeleeAttack>(2);
        var counter = Task<AiTaskMeleeAttack>(2.1f, "aggressiveondamage");
        var flee = Task<AiTaskFleeEntity>(1.32f);
        var bystander = Task<AiTaskSeekEntity>(1.5f, "aggressiveondamage");
        AccessTools.Field(typeof(AiTaskSeekEntity), "targetEntity").SetValue(bystander, other);
        var gate = AccessTools.Method(typeof(AiTaskManager), "ShouldExecuteTask");
        bool Allowed(IAiTask task) => (bool)gate.Invoke(manager, [task])!;
        void Start(IAiTask task)
        {
            manager.ActiveTasksBySlot[0] = task;
            ((Action<IAiTask>)AccessTools.Field(typeof(AiTaskManager), "OnTaskStarted").GetValue(manager)!)(task);
        }
        var guards = new Dictionary<long, PigDefence>();
        using var guard = new PigDefence(pig, manager, guards);
        guards[1] = guard;
        var peer = new FixtureWolf { Code = pig.Code, HerdId = pig.HerdId, Alive = true, World = world };
        using var peerGuard = new PigDefence(peer, peer.GetBehavior<EntityBehaviorTaskAI>()!.TaskManager, guards);
        guards[2] = peerGuard;
        player.Pos.X = 2;
        if (!PigDefence.Supported(pig) || PigDefence.Supported(piglet)
            || PigDefence.Supported(new EntityAgent { Code = new("other:pig-eurasian-adult-male") }))
            throw new Exception("Pig compatibility boundary.");
        if (Allowed(ordinary) || Allowed(retaliate) || Allowed(defend) || Allowed(melee) || Allowed(counter) || !Allowed(flee))
            throw new Exception("Proximity, unrelated piglets or herd alarms caused aggression.");
        Start(ordinary);
        if (manager.ActiveTasksBySlot[0] != null) throw new Exception("Forced seek bypassed defence gate.");
        piglet.HerdId = pig.HerdId;
        if (!Allowed(defend)) throw new Exception("Close threat to own piglet ignored.");
        Start(defend);
        if (!guard.ProtectingYoung || !peerGuard.Withdrawing || peerGuard.Allow(defend))
            throw new Exception("Pig herd took turns charging.");
        peerGuard.HurtBy(player);
        if (!peerGuard.Allow(retaliate)) throw new Exception("New damage to a herd member was ignored.");
        now += 400;
        player.Pos.X = 1;
        if (!Allowed(melee)) throw new Exception("Defensive rush did not hand off to melee.");
        manager.StopTask(0);
        Start(melee);
        if (manager.ActiveTasksBySlot[0] != melee) throw new Exception("Melee handoff cancelled.");
        manager.StopTask(0);
        if (!(bool)AccessTools.Field(typeof(AiTaskFleeEntity), "instafleenow").GetValue(flee)!)
            throw new Exception("No withdrawal after strike.");
        pig.CollidedHorizontally = true;
        for (int i = 0; i < 90; i++)
        {
            now += 1000;
            player.Pos.X = i % 3 == 0 ? 5 : 1;
            guard.Tick([player.Pos]);
            var strikeReady = i >= 4 && i % 3 != 0;
            if (Allowed(ordinary) || Allowed(retaliate) || Allowed(defend)
                || Allowed(melee) != strikeReady || Allowed(counter) != strikeReady)
                throw new Exception("Pig did not retain its target or space repeat strikes by reach and cooldown.");
        }
        guard.HurtBy(player);
        if (!Allowed(retaliate) || Allowed(bystander)) throw new Exception("Retaliation targeted wrong player.");
        Start(retaliate);
        now += 4100;
        guard.Tick([player.Pos]);
        if (manager.ActiveTasksBySlot[0] != null || Allowed(retaliate) || !guard.Withdrawing)
            throw new Exception("Retaliation failed to time out.");
        now += 21000;
        player.Pos.X = 18;
        guard.Tick([player.Pos]);
        now += 5000;
        guard.Tick([player.Pos]);
        player.Pos.X = 1;
        if (!Allowed(melee) || !Allowed(defend)) throw new Exception("Fresh encounter never rearmed.");
        Start(defend);
        player.Pos.X = 7;
        guard.Tick([player.Pos]);
        if (manager.ActiveTasksBySlot[0] != null || !guard.Withdrawing)
            throw new Exception("Pig chased player away from piglet.");
        pig.WatchedAttributes.SetBool("tamed", true);
        if (!Allowed(ordinary)) throw new Exception("Owned pig AI was restricted.");
        pig.WatchedAttributes.SetBool("tamed", false);
        guard.Dispose();
        if (!Allowed(ordinary)) throw new Exception("Pig task subscription leaked.");
        Console.WriteLine("PASS native pig tasks: forced charge, spaced repeat strikes, withdrawal, attacker, leash, reset");
    }

    private static void CheckMovement()
    {
        var animal = new EntityAgent();
        animal.Alive = true;
        animal.State = EnumEntityState.Active;
        var manager = new AiTaskManager(animal);
        object Empty(Type t) => System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
        var wolf = new AssetLocation("game:wolf-eurasian-adult-male");
        if (VerifiedWolf(wolf, manager)) throw new Exception("Empty task list unexpectedly eligible.");
        manager.AllTasks.Add((IAiTask)Empty(typeof(AiTaskSeekEntity)));
        manager.AllTasks.Add((IAiTask)Empty(typeof(AiTaskWander)));
        if (!VerifiedWolf(wolf, manager) || VerifiedWolf(new AssetLocation("other:wolf-eurasian-adult-male"), manager))
            throw new Exception("Wolf task compatibility gate failed.");
        var walking = new AnimationMetaData { Code = "walk", Animation = "walk" }.Init();
        if (Movement.SelectTravelAnimation([walking], true) != walking
            || Movement.SelectTravelAnimation([walking], false) != walking
            || Movement.SelectTravelAnimation([], false) != null)
            throw new Exception("Travel animation fallback did not preserve available stock locomotion.");
        if (Seraph.Client.WildlifeStride.Rate("run", 6, 24, 1) < 2
            || Seraph.Client.WildlifeStride.Rate("canter", 6, 24, 1) <= 1.5
            || Seraph.Client.WildlifeStride.Rate("walk", .02, 56, 1) != .45f)
            throw new Exception("Travel animation speed did not track rendered displacement.");
        var bait = new Source(20, 0, 0, 0, SourceKind.Bait, 40);
        if (!UnsafeApproach(animal.Pos, bait, new EntityPos { X = 6 }, 5)
            || UnsafeApproach(animal.Pos, bait, new EntityPos { X = 30 }, 5)
            || ScentModel.ResponseForAnimal("game:pig-eurasian-baby-female") != ScentResponse.Avoid)
            throw new Exception("Piglet or unguarded bait policy.");
        var path = new TestPath(animal);
        var point = new Vec3d(12, 1, 3);
        var pursuit = new Movement(animal, manager, path, point, false, true, 0, false, pursuit: true);
        if (!pursuit.Begin() || !pursuit.Redirect(new Source(17, 1, 4, 0, SourceKind.LivePrey, 18))
            || path.Goal?.X != 17 || !path.Active || pursuit.Expired(.5))
            throw new Exception("A moving prey update interrupted the chase.");
        pursuit.Detach();
        var move = new Movement(animal, manager, path, point, false, true, 0, false);
        if (!move.Begin() || path.Goal != point || manager.AllTasks.Count != 2)
            throw new Exception("External movement did not seek point independently.");
        for (var second = 5; second <= 40; second += 5)
        {
            animal.Pos.SetPos(second / 5d, 0, 0);
            if (move.Expired(second)) throw new Exception("Moving animal was cut off by the old short timeout.");
        }
        if (!move.Expired(45) || !move.Failed) throw new Exception("Long navigation did not retain a hard safety bound.");
        move.Detach();
        if (path.Active) throw new Exception("External movement was not released.");
        var stuck = new Movement(animal, manager, path, point, false, true, 100, false);
        if (!stuck.Begin() || stuck.Expired(102.4) || !stuck.Expired(102.5) || !stuck.Failed)
            throw new Exception("Stationary animal navigation was not released as stuck.");
        stuck.Detach();
        var native = new Movement(animal, manager, path, point, true, true, 0, true);
        if (!native.Begin() || !manager.AllTasks.Contains(native) || !native.ShouldExecute())
            throw new Exception("Wolf task registration failed.");
        native.StartExecute();
        if (!path.Flee || !native.ContinueExecute(.1f)) throw new Exception("Wolf did not flee.");
        native.FinishExecute(false);
        native.Detach();
        AiTaskRegistry.TaskCodes.Remove(typeof(Movement));
        if (manager.AllTasks.Count != 2 || path.Active) throw new Exception("Native movement cleanup failed.");
    }

    private sealed class TestPath(EntityAgent animal) : PathTraverserBase(animal)
    {
        internal Vec3d? Goal;
        internal bool Flee;
        protected override bool BeginGo() => true;
        public override void Stop() => Active = false;
        public override bool NavigateTo_Async(Vec3d target, float speed, float distance, Action reached, Action stuck,
            Action noPath, int depth, int tolerance, EnumAICreatureType? type)
        { Goal = target; return Active = true; }
        public override bool Flee_Async(Vec3d target, float distance, float speed, Action reached, Action stuck,
            Action noPath, int depth, EnumAICreatureType? type)
        { Goal = target; Flee = true; return Active = true; }
    }
}
