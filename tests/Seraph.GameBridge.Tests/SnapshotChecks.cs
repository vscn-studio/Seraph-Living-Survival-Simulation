using System.Collections;
using System.Reflection;
using Seraph;
using Seraph.Application;
using Seraph.Core.Framework;
using Seraph.Core.Simulation;
using Seraph.Core.State;
using Seraph.Diagnostics;
using Seraph.Network;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Common.Entities;

internal static class SnapshotChecks
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static long Measure(string name, Action action, int count)
    {
        for (var i = 0; i < 64; i++) action();
        var begin = System.Diagnostics.Stopwatch.GetTimestamp();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < count; i++) action();
        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / count;
        var us = System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalMicroseconds / count;
        Console.WriteLine($"PERF {name}: {bytes} B/op, {us:F2} us/op ({count} calls)");
        return bytes;
    }

    internal static void Run((HerbalMedicinalsCompatibility Bridge, EntityPlayer Patient)? medication = null)
    {
        foreach (var requested in new[] { false, true })
        {
            var hello = RoundTrip(new ClientHello { RequestPanelDetails = requested, RequestDiagnostics = true });
            Require(hello.RequestPanelDetails == requested && hello.RequestDiagnostics
                && hello.ProtocolVersion == Protocol.Version, "Panel detail preference changed during protobuf serialization.");
        }
        using (var legacy = new MemoryStream([0x08, (byte)Protocol.Version]))
            Require(ProtoBuf.Serializer.Deserialize<ClientHello>(legacy).RequestPanelDetails,
                "A legacy hello without the new field disabled panel details.");

        BedRestChecks.InitializeTranslations();
        var entity = medication?.Patient ?? new EntityPlayer { Alive = true };
        var inventory = (IPlayerInventoryManager)RoutingProxy.Make(typeof(IPlayerInventoryManager), (m, _) =>
            m.Name == "get_ActiveHotbarSlot" ? new DummySlot() : throw new Exception(m.Name));
        var player = FixturePlayer.Make(entity, inventory);
        player.WorldData = (IWorldPlayerData)RoutingProxy.Make(typeof(IWorldPlayerData), (m, _) =>
            m.Name == "get_CurrentGameMode" ? EnumGameMode.Survival : throw new Exception(m.Name));
        var calendar = RoutingProxy.Make(typeof(IGameCalendar), (m, _) => m.Name switch {
            "get_HoursPerDay" => (object)24f, "get_TotalHours" => 12d, _ => throw new Exception(m.Name)
        });
        var blockReads = 0;
        var air = new Block { Code = new("game:air"), BlockId = 0 };
        var accessor = RoutingProxy.Make(typeof(IBlockAccessor), (m, _) => {
            if (m.Name == "GetBlock") { blockReads++; return air; }
            throw new Exception(m.Name);
        });
        var world = (IServerWorldAccessor)RoutingProxy.Make(typeof(IServerWorldAccessor), (m, _) => m.Name switch {
            "get_Side" => EnumAppSide.Server, "get_Calendar" => calendar, "get_ElapsedMilliseconds" => 1000L,
            "get_BlockAccessor" => accessor, "PlayerByUid" => player, _ => throw new Exception(m.Name)
        });
        var logger = RoutingProxy.Make(typeof(ILogger), (_, _) => null);
        var save = RoutingProxy.Make(typeof(ISaveGame), (m, _) => m.Name == "get_SavegameIdentifier" ? "new-world" : throw new Exception(m.Name));
        var manager = RoutingProxy.Make(typeof(IWorldManagerAPI), (m, _) => m.Name == "get_SaveGame" ? save : throw new Exception(m.Name));
        var api = (ICoreServerAPI)RoutingProxy.Make(typeof(ICoreServerAPI), (m, _) => m.Name switch {
            "get_World" => world, "get_Logger" => logger,
            "get_WorldManager" => manager, "get_Side" => EnumAppSide.Server,
            "GetOrCreateDataPath" => TestArtifacts.DirectoryPath("snapshots"), _ => throw new Exception(m.Name)
        });
        entity.World = world;
        entity.Api = api;
        entity.WatchedAttributes.SetString("playerUID", player.PlayerUID);
        var server = new ServerCoordinator(api);
        var type = typeof(ServerCoordinator);
        var capabilities = CapabilityRegistry.Create(new(), []);
        type.GetField("capabilities", All)!.SetValue(server, capabilities);
        type.GetField("barrier", All)!.SetValue(server, new SideEffectBarrier("survival", capabilities));
        using var diagnostics = new RuntimeDiagnostics(api, 1);
        type.GetField("diagnostics", All)!.SetValue(server, diagnostics);
        var sent = new List<ServerSnapshot>();
        var catalogs = 0;
        type.GetField("channel", All)!.SetValue(server,
            RoutingProxy.Make(typeof(IServerNetworkChannel), (m, a) => {
                if (m.Name == "SendPacket" && a![0] is FoodCatalogMessage) { catalogs++; return null; }
                if (m.Name == "SendPacket") { sent.Add((ServerSnapshot)a![0]!); return null; }
                throw new Exception(m.Name);
            }));
        var sessionType = type.GetNestedType("Session", All)!;
        var skillHook = type.GetMethod("BuildFunctionMetrics", All)!;
        Require(skillHook.ReturnType == typeof(PanelMetric[])
            && skillHook.GetParameters().Select(p => p.ParameterType).SequenceEqual([sessionType, typeof(PanelMetric[])]),
            "Seraph Civilization Patches requires the two-parameter function metric builder.");
        var session = Activator.CreateInstance(sessionType, All, null, [player], null)!;
        ((IDictionary)type.GetField("sessions", All)!.GetValue(server)!).Add(player.PlayerUID, session);
        void Set(string name, object value) => sessionType.GetProperty(name)!.SetValue(session, value);
        var snapshotMethod = type.GetMethod("Snapshot", All)!;
        ServerSnapshot Snapshot(bool forceDiagnostics = false) => (ServerSnapshot)snapshotMethod.Invoke(server, [session, forceDiagnostics])!;
        string[] Lines(string method) => (string[])type.GetMethod(method, All)!.Invoke(server, [session])!;
        void Hello(ClientHello hello) => type.GetMethod("OnHello", All)!.Invoke(server, [player, RoundTrip(hello)]);
        var cache = (IDictionary)sessionType.GetProperty("SnapshotTextCache")!.GetValue(session)!;
        var body = BodyState.Create();
        var frame = FrameworkState.Create(player.PlayerUID);
        Set("Environment", EnvironmentSample.Neutral);
        Set("LastGoodSampleSeconds", 1d);
        Set("FoodCatalogSent", true);

        if (medication is { } test)
        {
            type.GetField("medicinals", All)!.SetValue(server, test.Bridge);
            var snapshot = RoundTrip(Snapshot());
            var rows = snapshot.RecoveryMetrics.Where(r => r.Key.StartsWith("syndrome-med-")).ToArray();
            Require(rows.Length == 21 && rows[0].Text.Contains("过量中毒") && rows[0].Detail.Contains("来源：")
                && snapshot.StatusIcons.Count(icon => icon.Key == "med-poison") == 1
                && snapshot.StatusMetrics.Single(r => r.Key == "pain").Detail.Contains("毛地黄")
                && !snapshot.ClinicalEffects.Any(e => e.Key.StartsWith("med-")), "Medication missing or duplicated in snapshot.");
            entity.Attributes.RemoveAttribute("herbalmedicinals");
            var cleared = RoundTrip(Snapshot());
            Require(!cleared.RecoveryMetrics.Any(r => r.Key.StartsWith("syndrome-med-"))
                && !cleared.StatusIcons.Any(icon => icon.Key.StartsWith("med-"))
                && !cleared.StatusMetrics.Single(r => r.Key == "pain").Detail.Contains("毛地黄"),
                "Stale medication rows, pain or icon after clearing.");
            Console.WriteLine("PASS medication rows, sources, pain, HUD and removal in server snapshots");
            return;
        }

        Hello(new() { RequestPanelDetails = false });
        var closed = sent.Single();
        Require(PanelLines(closed).All(lines => lines.Length == 0)
            && cache.Count == 2, "Closed panels built or transmitted detail text.");
        Require(closed.StatusMetrics.Length > 0 && closed.TemperatureMetrics.Length > 0 && closed.RecoveryMetrics.Length > 0
            && closed.FunctionMetrics.Length > 0 && closed.Nutrients.Length > 0 && closed.Gauges.Length > 0,
            "Closing panels interrupted HUD or metric trend inputs.");
        Require(closed.Functions is not null && ReferenceEquals(closed.Functions, closed.Exertion!.Functions)
            && ReferenceEquals(closed.FunctionMetrics.Single(m => m.Key == "healingrate"),
                closed.RecoveryMetrics.Single(m => m.Key == "healingrate")), "Snapshot projections were rebuilt for separate consumers.");
        var closedBlockReads = blockReads;
        blockReads = 0;
        Hello(new());
        var open = sent[^1];
        Require(PanelLines(open).All(lines => lines.Length > 0), "Legacy/default hello omitted panel details.");
        Require(blockReads == closedBlockReads && blockReads > 0, "Panel details repeated the world water query.");
        Require(open.Sequence > closed.Sequence && open.Summary == string.Join("\n", open.PublicLines),
            "Snapshot sequence or public summary diverged.");
        var repeated = Snapshot();
        Require(ReferenceEquals(open.PublicLines, repeated.PublicLines)
            && ReferenceEquals(open.InteractionLines, repeated.InteractionLines)
            && PanelLines(open).Where((_, index) => index != 5)
                .Zip(PanelLines(repeated).Where((_, index) => index != 5), ReferenceEquals).All(same => same),
            "Unchanged localized text bypassed the session cache.");
        Require(Serialize(closed).Length < Serialize(open).Length, "Closed-panel snapshot did not reduce serialized payload.");
        var copy = RoundTrip(closed);
        Require(PanelLines(copy).All(lines => lines.Length == 0) && copy.StatusMetrics.Length == closed.StatusMetrics.Length,
            "A compact snapshot lost metric arrays during serialization.");

        Set("WantsPanelDetails", false);
        // Include a clothed player with regional exposure and wounds. Neutral,
        // uninjured snapshots skip most of the thermal and injury work.
        var clothed = EnvironmentSample.Neutral with {
            AirTemperatureC = -4, RadiantTemperatureC = 3, WindSpeedMps = 2, ClothingInsulationClo = 1.5,
            ColdExposureByRegion = new Dictionary<string, double> { ["left-arm"] = .2, ["right-hand"] = .8, ["head-neck"] = .4 }
        };
        var injured = frame with { Wounds = [
            new() { EventSequence = 1, Region = "left-arm", Kind = WoundKind.Cut, Severity = .45 },
            new() { EventSequence = 2, Region = "chest", Kind = WoundKind.Contusion, Severity = .35 },
            new() { EventSequence = 3, Region = "right-foot", Kind = WoundKind.Sprain, Severity = .6 }
        ] };
        Set("Environment", clothed);
        Set("Framework", injured);
        var kernel = new SimulationKernel(BodyProfile.Default);
        // Guard allocations with headroom for runtime variation. Wall time is informational.
        Require(Measure("body functions", () => BodyFunctionResolver.Evaluate(injured, body, BodyProfile.Default), 10000) < 2048,
            "Regional function evaluation rebuilt temporary collections.");
        Require(Measure("equivalent temperature", () => kernel.EquivalentTemperatureC(clothed), 5000) < 1024,
            "Heat search cloned the environment on each iteration.");
        Require(Measure("closed snapshot", () => Snapshot(), 512) < 48000,
            "Closed-panel snapshot exceeded its allocation budget.");
        static IEnumerable<PanelMetric> Metrics(ServerSnapshot snapshot) => snapshot.StatusMetrics
            .Concat(snapshot.TemperatureMetrics).Concat(snapshot.FunctionMetrics).Concat(snapshot.RecoveryMetrics);
        static (string, double, double, double, bool, bool, string, string) Value(PanelMetric m)
            => (m.Key, m.Value, m.Maximum, m.Minimum, m.Available, m.Bar, m.Unit, m.Text);
        var compact = RoundTrip(Snapshot());
        Hello(new());
        var detailed = RoundTrip(sent[^1]);
        Require(Metrics(compact).All(m => m.Detail.Length == 0)
            && detailed.RecoveryMetrics.Count(m => m.Key.StartsWith("wound-") && m.Detail.Length > 0) == 3
            && detailed.FunctionMetrics.Single(m => m.Key == "mobility").Detail.Length > 0
            && Metrics(compact).Select(Value).SequenceEqual(Metrics(detailed).Select(Value))
            && Serialize(compact.StatusIcons).SequenceEqual(Serialize(detailed.StatusIcons))
            && Serialize(compact.ClinicalEffects).SequenceEqual(Serialize(detailed.ClinicalEffects))
            && Serialize(compact.Gauges).SequenceEqual(Serialize(detailed.Gauges)),
            "Panel toggle changed live metrics, effects or HUD data, or failed to restore hover text.");
        Hello(new() { RequestPanelDetails = false });
        Set("Environment", EnvironmentSample.Neutral);
        Set("Framework", frame);
        Set("WantsDiagnostics", true);
        Require(!Snapshot(true).CanViewDiagnostics && PanelLines(Snapshot(true)).All(lines => lines.Length == 0),
            "A non-admin detail request bypassed diagnostic permissions.");
        player.Administrator = true;
        var diagnostic = Snapshot();
        Require(diagnostic.CanViewDiagnostics && diagnostic.DebugValues.Length > 0
            && PanelLines(diagnostic).All(lines => lines.Length > 0), "Diagnostics omitted the full panel projection.");
        Set("WantsDiagnostics", false);
        Require(Snapshot(true).CanViewDiagnostics && PanelLines(Snapshot()).All(lines => lines.Length == 0),
            "Forced diagnostics changed the persistent detail preference.");
        player.Administrator = false;

        Set("Interactions", new InteractionState { BowelUnits = 100.49 });
        var bowel = Lines("InteractionLines");
        Set("Interactions", new InteractionState { BowelUnits = 100.51 });
        Require(bowel[0] != Lines("InteractionLines")[0], "Rounded bowel text remained stale across a display boundary.");
        Set("Interactions", new InteractionState());
        Set("State", body with { CoreTemperatureC = 37.0049 });
        var temperature = Lines("PanelTemperatureLines");
        Set("State", body with { CoreTemperatureC = 37.0051 });
        Require(temperature[0] != Lines("PanelTemperatureLines")[0], "Temperature cache missed a display rounding boundary.");
        Set("State", body with { BodyWaterL = BodyProfile.Default.ReferenceBodyWaterL - .00049 });
        var hydration = Lines("PanelHydrationLines");
        Set("State", body with { BodyWaterL = BodyProfile.Default.ReferenceBodyWaterL - .00051 });
        Require(hydration[0] != Lines("PanelHydrationLines")[0], "Hydration cache missed a gram display boundary.");

        foreach (var (lowBody, lowFrame, highBody, highFrame, advice) in new[] {
            (body with { BodyWaterL = BodyProfile.Default.ReferenceBodyWaterL - .79999 }, frame,
                body with { BodyWaterL = BodyProfile.Default.ReferenceBodyWaterL - .80001 }, frame, "advice-drink"),
            (body, frame with { Fatigue = .59999 }, body, frame with { Fatigue = .60001 }, "advice-sleep"),
            (body with { SleepPressure = .69999 }, frame, body with { SleepPressure = .70001 }, frame, "advice-sleep"),
            (body, frame with { Pain = .04999 }, body, frame with { Pain = .05001 }, "advice-wound")
        })
        {
            Set("State", lowBody); Set("Framework", lowFrame);
            var before = Lines("PublicLines");
            Set("State", highBody); Set("Framework", highFrame);
            var after = Lines("PublicLines");
            Require(before[2..6].SequenceEqual(after[2..6]) && before[^1] != after[^1]
                && after[^1].Contains(LocalizedText.GetL(player.LanguageCode, "vsslssmod:" + advice)),
                "Advice threshold was hidden by an unchanged rounded cache key: " + advice);
        }
        Set("Framework", frame);
        Set("State", body with { SleepPressure = .69999 });
        var recovery = Lines("PanelRecoveryLines");
        Set("State", body with { SleepPressure = .70001 });
        Require(recovery[2] == Lines("PanelRecoveryLines")[2] && recovery[4] != Lines("PanelRecoveryLines")[4],
            "Recovery advice did not update at the sleep threshold.");

        Set("State", body with { GlycogenEnergyKJ = 100.24 * 4.184, FatEnergyKJ = 100.24 * 4.184 });
        var nutrition = Lines("PanelNutritionLines");
        Set("State", body with { GlycogenEnergyKJ = 100.26 * 4.184, FatEnergyKJ = 100.26 * 4.184 });
        var energy = Lines("PanelNutritionLines");
        Require(nutrition[0] != energy[0] && nutrition[1..3].SequenceEqual(energy[1..3]),
            "Total energy cache missed a sum boundary while individual reserves rounded equally.");
        Set("Profile", BodyProfile.Default with {
            GlycogenCapacityKJ = BodyProfile.Default.GlycogenCapacityKJ + 418.4,
            FatCapacityKJ = BodyProfile.Default.FatCapacityKJ + 418.4,
            MaximumGutEnergyKJ = BodyProfile.Default.MaximumGutEnergyKJ + 418.4
        });
        var capacity = Lines("PanelNutritionLines");
        Require(energy.Take(4).Zip(capacity.Take(4), (before, after) => before != after).All(changed => changed),
            "Nutrition cache omitted a profile capacity.");
        Set("Profile", BodyProfile.Default);
        Set("State", body);
        Set("WantsPanelDetails", true);
        var chinese = Snapshot();
        player.LanguageCode = "en";
        var english = Snapshot();
        Require(chinese.PublicLines[0] != english.PublicLines[0]
            && chinese.InteractionLines[0] != english.InteractionLines[0]
            && PanelLines(chinese).Zip(PanelLines(english), (before, after) => before[0] != after[0]).All(changed => changed),
            "Language changes reused stale localized cache entries.");
        var slots = cache.Count;
        for (var i = 0; i < 100; i++)
        {
            Set("Interactions", new InteractionState { BowelUnits = i });
            Lines("InteractionLines");
        }
        Require(cache.Count == slots, "Changing text values grew the session cache.");

        using var context = new PerformanceContext(api);
        context.Start("server", "snapshot-check");
        Snapshot();
        var report = context.Stop("snapshot-check")!;
        foreach (var scope in new[] { "build", "stage.base", "stage.metrics", "stage.panel", "stage.diagnostics", "stage.assemble" })
            Require(report.Metrics.TryGetValue("vsslssmod:server.snapshot." + scope, out var metric)
                && metric.Count == 1 && metric.TotalMs >= 0 && metric.AllocatedBytes >= 0,
                "Snapshot stage missing from the performance capture: " + scope);
        // Fill the last fraction of a gram, then publish a fresh window while still full.
        Set("Interactions", new InteractionState { BowelUnits = 4999.997 });
        Set("Framework", frame with { Blood = new() { WasteMl = 10 } });
        var settle = type.GetMethod("SettleCalendarPeriod", All)!;
        for (var window = 0; window < 2; window++)
        {
            Set("ResetFlowWindow", true);
            type.GetMethod("BeginFlowWindow", All)!.Invoke(null, [session, true]);
            Require((bool)settle.Invoke(server, [session, new CalendarSleepPeriod(1d / 3600, false, 1)])!,
                "Full bowel interrupted server physiology.");
            var full = Snapshot();
            Require(full.BowelUnits == BowelSettlement.CapacityG
                && (bool)type.GetMethod("ReadyForAction", All)!.Invoke(server, [player, null])!,
                "Filling the bowel blocked player actions.");
            foreach (var key in new[] { "heatproduction", "heatloss", "heatbalance", "sweat", "shivering" })
                Require(full.TemperatureMetrics.Single(m => m.Key == key).Available,
                    "Full bowel interrupted thermal readings: " + key);
        }
        Console.WriteLine("PASS full bowel preserves action readiness and live thermal readings across snapshots");

        // A new world may finish loading well before selection or a modded spawn.
        var sessions = (IDictionary)type.GetField("sessions", All)!.GetValue(server)!;
        sessions.Clear();
        sent.Clear();
        typeof(EntityPlayer).GetProperty("Properties")!.SetValue(entity,
            new EntityProperties { Server = new EntityServerProperties([], new()) });
        void Resume() => type.GetMethod("ResumePendingHellos", All)!.Invoke(server, null);
        player.ConnectionState = EnumClientState.Connected;
        Hello(new());
        type.GetMethod("OnDisconnect", All)!.Invoke(server, [player]);
        player.ConnectionState = EnumClientState.Playing;
        Resume();
        Require(sessions.Count == 0 && sent.Count == 0, "A disconnected hello started a session.");
        player.ConnectionState = EnumClientState.Connected;
        Hello(new());
        Hello(new() { RequestPanelDetails = false });
        Resume();
        Require(sessions.Count == 0 && sent.Count == 0, "An early hello created a session or sent a blank snapshot.");
        player.ConnectionState = EnumClientState.Playing;
        Resume();
        Resume();
        type.GetMethod("OnReady", All)!.Invoke(server, [player]);
        Require(sent.Count == 1 && sent[0].Sequence == 1 && sent[0].StatusMetrics.Length > 0
            && PanelLines(sent[0]).All(lines => lines.Length == 0) && catalogs == 1,
            "Playing recovery missed, duplicated or ignored the latest pending hello.");
        Console.WriteLine("PASS delayed player readiness, disconnect cleanup, first snapshot and missing ready event");
        Console.WriteLine($"PASS snapshot protobuf compatibility, on-demand details, shared projections, bounded localized caches and invalidation, five stage timings; payload {Serialize(open).Length} -> {Serialize(closed).Length} bytes with panels closed");
    }

    private static string[][] PanelLines(ServerSnapshot snapshot) => [snapshot.PanelStatusLines, snapshot.PanelTemperatureLines,
        snapshot.PanelNutritionLines, snapshot.PanelRecoveryLines, snapshot.PanelHydrationLines, snapshot.PanelWoundLines];

    private static byte[] Serialize<T>(T value)
    {
        using var stream = new MemoryStream();
        ProtoBuf.Serializer.Serialize(stream, value);
        return stream.ToArray();
    }

    private static T RoundTrip<T>(T value)
    {
        using var stream = new MemoryStream(Serialize(value));
        return ProtoBuf.Serializer.Deserialize<T>(stream);
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
