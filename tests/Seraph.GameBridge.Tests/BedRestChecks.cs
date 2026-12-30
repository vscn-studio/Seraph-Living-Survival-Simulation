using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Seraph;
using Seraph.Client;
using Seraph.Core.State;
using Seraph.Core.Simulation;
using Seraph.Network;
using Seraph.World;
using Seraph.Core.Framework;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

internal static class BedRestChecks
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private sealed class BedPlayer : EntityPlayer
    {
        public override IAnimationManager AnimManager { get; set; } = null!;
        public IMountableSeat? Accepted;
        public override bool TryMount(IMountableSeat seat) { Accepted = seat; return base.TryMount(seat); }
    }

    private sealed class ClientBedPlayer : EntityPlayer
    {
        public override bool TryMount(IMountableSeat seat) => seat is BlockEntityBed;
    }

    private static void ClientAdmission(BedRestSnapshot rest, ILandClaimAPI claims, IBlockAccessor accessor, ITreeAttribute config)
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> call) => (T)RoutingProxy.Make(typeof(T), call);
        var entity = new ClientBedPlayer();
        var player = FixtureClientPlayer.Make(entity);
        var world = Proxy<IClientWorldAccessor>((m, _) => m.Name switch {
            "get_Side" => EnumAppSide.Client, "get_Player" => player, "get_Claims" => claims,
            "get_BlockAccessor" => accessor, "get_Config" => config, _ => throw new Exception(m.Name)
        });
        var bridge = (SeraphClientBridge)RuntimeHelpers.GetUninitializedObject(typeof(SeraphClientBridge));
        typeof(SeraphClientBridge).GetField("channel", Flags)!.SetValue(bridge,
            Proxy<IClientNetworkChannel>((m, _) => m.Name == "get_Connected" ? true : throw new Exception(m.Name)));
        var packet = new ServerSnapshot { BedRest = rest };
        typeof(SeraphClientBridge).GetProperty("Snapshot")!.SetValue(bridge, packet);
        var received = typeof(SeraphClientBridge).GetProperty("LastReceivedUtc")!;
        received.SetValue(bridge, DateTime.UtcNow);
        var mod = new SeraphModSystem();
        typeof(SeraphModSystem).GetProperty("ClientBridge")!.SetValue(mod, bridge);
        var loader = Proxy<IModLoader>((m, _) => m.Name == "GetModSystem" ? mod : throw new Exception(m.Name));
        string? error = null;
        var api = Proxy<ICoreClientAPI>((m, args) => {
            if (m.Name == "TriggerIngameError") { error = (string)args![2]!; return null; }
            return m.Name switch {
                "get_World" => world, "get_Side" => EnumAppSide.Client, "get_ModLoader" => loader,
                _ => throw new Exception(m.Name)
            };
        });
        entity.Api = api;
        entity.World = world;
        typeof(Entity).GetProperty("Properties")!.SetValue(entity,
            new EntityProperties { Client = new EntityClientProperties([], new()) });
        entity.WatchedAttributes.SetAttribute("tiredness", new TreeAttribute());
        var tired = new EntityBehaviorTiredness(entity);
        entity.SidedProperties.Behaviors.Add(tired);
        var bed = new BlockBed { Code = new("game:bed-wood-head-north") };
        typeof(CollectibleObject).GetField("api", Flags)!.SetValue(bed, api);
        bool Click() => bed.OnBlockInteractStart(world, player, new BlockSelection { Position = new(0, 0, 0, 0) });
        Require(Click() && error is null && tired.Tiredness == 0,
            "Client rejected a ready server snapshot with a missing admission attribute: " + error);
        packet.BedRest = new() { SleepAdmission = (int)SleepAdmission.Water };
        Require(!Click() && error == Vintagestory.API.Config.Lang.Get("vsslssmod:sleep-water"),
            "Client lost the authoritative water refusal.");
        packet.BedRest = rest;
        received.SetValue(bridge, DateTime.UtcNow.AddMinutes(-1));
        Require(!Click(), "Expired bed snapshot bypassed native tiredness.");
        entity.WatchedAttributes.SetInt(BedRestProperties.AdmissionAttribute, (int)SleepAdmission.Ready);
        Require(Click(), "Client ignored the replicated gate when no fresh snapshot was available.");
    }

    internal static void InitializeTranslations()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        foreach (var locale in new[] { "en", "zh-cn" })
        {
            var translation = new Vintagestory.API.Config.TranslationService(locale, null!, null!,
                Vintagestory.API.Client.EnumLinebreakBehavior.AfterWord);
            var entries = new Dictionary<string, string>();
            foreach (var domain in new[] { "vsslssmod", "game" })
            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(root, "assets", domain, "lang", locale + ".json")))!)
                entries[domain + ":" + pair.Key] = pair.Value;
            typeof(Vintagestory.API.Config.TranslationService).GetField("entryCache", Flags)!
                .SetValue(translation, entries);
            typeof(Vintagestory.API.Config.TranslationService).GetField("loaded", Flags)!
                .SetValue(translation, true);
            Vintagestory.API.Config.Lang.AvailableLanguages[locale] = translation;
        }
        Vintagestory.API.Config.Lang.ChangeLanguage("zh-cn");
    }

    internal static void Run(bool samplingOnly = false, BlockEntityBed? modular = null, IBlockAccessor? bedParts = null)
    {
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> call) => (T)RoutingProxy.Make(typeof(T), call);
        var entity = new BedPlayer { Alive = true };
        var player = FixturePlayer.Make(entity, modular is null ? null! : Proxy<IPlayerInventoryManager>((m, _) =>
            m.Name == "get_ActiveHotbarSlot" ? null : throw new Exception(m.Name)));
        var mode = EnumGameMode.Survival;
        player.WorldData = Proxy<IWorldPlayerData>((m, _) => m.Name switch {
            "get_CurrentGameMode" => mode, "set_FreeMove" => null, _ => throw new Exception(m.Name)
        });
        var bed = modular?.Block as BlockBed ?? new BlockBed { Code = new("game:bed-wood-head-north"), Attributes = JsonObject.FromJson("{\"sleepEfficiency\":0.79166666}") };
        var bedEntity = modular ?? new BlockEntityBed { Block = bed, Pos = new(0, 0, 0, 0) };
        // Skip world collision/teleport queries on unmount, retaining the native mount and sleep lifecycle.
        typeof(BlockEntityBed).GetField("blockBroken", Flags)!.SetValue(bedEntity, true);
        var claims = Proxy<ILandClaimAPI>((m, _) => m.Name == "TryAccess" ? true : throw new Exception(m.Name));
        var accessor = bedParts ?? Proxy<IBlockAccessor>((m, _) => m.Name switch {
            "GetBlockEntity" => bedEntity, "MarkBlockEntityDirty" => null, _ => throw new Exception(m.Name)
        });
        var config = new TreeAttribute(); config.SetString("temporalStormSleeping", "1");
        double hours = 10;
        var calendar = Proxy<IGameCalendar>((m, _) => m.Name switch {
            "get_TotalHours" => (object)hours, "get_HoursPerDay" => 24f, "get_SpeedOfTime" => 30f, _ => throw new Exception(m.Name)
        });
        IPlayer[] online = [player];
        var world = Proxy<IServerWorldAccessor>((m, args) => m.Name switch {
            "get_AllOnlinePlayers" => online, "get_Side" => EnumAppSide.Server, "get_Claims" => claims, "get_BlockAccessor" => accessor,
            "get_Config" => config, "get_Calendar" => calendar, "PlayerByUid" => online.Single(p => p.PlayerUID == (string)args![0]!), "get_ElapsedMilliseconds" => 1000L,
            _ => throw new Exception(m.Name)
        });
        var tasks = new Queue<Action>();
        var events = Proxy<IServerEventAPI>((m, a) => m.Name switch {
            "RegisterGameTickListener" => 1L, "UnregisterGameTickListener" => null,
            "EnqueueMainThreadTask" => Enqueue((Action)a![0]!), _ => throw new Exception(m.Name)
        });
        object? Enqueue(Action task) { tasks.Enqueue(task); return null; }
        var logger = Proxy<ILogger>((m, _) => m.Name == "Warning" ? null : throw new Exception(m.Name));
        var api = Proxy<ICoreServerAPI>((m, _) => m.Name switch {
            "get_World" => world, "get_Side" => EnumAppSide.Server, "get_Event" => events,
            "get_Logger" => logger, _ => throw new Exception(m.Name)
        });
        entity.World = world; entity.Api = api; bedEntity.Api = api;
        typeof(CollectibleObject).GetField("api", Flags)!.SetValue(bed, api);
        typeof(Entity).GetProperty("Properties")!.SetValue(entity, new EntityProperties { Server = new EntityServerProperties([], new()) });
        entity.WatchedAttributes.SetString("playerUID", player.PlayerUID);
        entity.WatchedAttributes.SetAttribute("tiredness", new TreeAttribute());
        var tired = new EntityBehaviorTiredness(entity);
        entity.SidedProperties.Behaviors.Add(tired);
        var mod = typeof(SeraphModSystem).Assembly;
        var serverType = mod.GetType("Seraph.Server.ServerCoordinator", true)!;
        var server = Activator.CreateInstance(serverType, [api])!;
        serverType.GetField("capabilities", Flags)!.SetValue(server,
            Seraph.Application.CapabilityRegistry.Create(new(), []));
        var sessionType = serverType.GetNestedType("Session", Flags)!;
        var session = Activator.CreateInstance(sessionType, Flags, null, [player], null)!;
        ((IDictionary)serverType.GetField("sessions", Flags)!.GetValue(server)!).Add(player.PlayerUID, session);
        if (samplingOnly) { FlowSamplingChecks.Run(serverType, server, sessionType, session); return; }
        void Pressure(double pressure)
        {
            sessionType.GetProperty("State")!.SetValue(session, BodyState.Create() with { SleepPressure = pressure });
            serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
        }
        void Set(string name, object value) => sessionType.GetProperty(name)!.SetValue(session, value);
        void Call(string method) => serverType.GetMethod(method, Flags)!.Invoke(server, [session]);
        Set("LastGoodSampleSeconds", 1d);
        Set("Environment", EnvironmentSample.Neutral);
        using var shared = new SleepHooks();
        var nativeBridge = mod.GetType("Seraph.Server.NativeCalendarBridge", true)!;
        using var bridge = (IDisposable)Activator.CreateInstance(nativeBridge, Flags, null, [server], null)!;
        var selection = new BlockSelection { Position = bedEntity.Pos, Face = BlockFacing.UP };
        void Mount()
        {
            tired.Tiredness = 12;
            Require(bed.OnBlockInteractStart(world, player, selection), "Native bed interaction failed.");
            while (tasks.TryDequeue(out var task)) task();
            Require(tired.IsSleeping && ReferenceEquals(entity.MountedOn, bedEntity)
                && ReferenceEquals(bedEntity.MountedBy, entity), "Native bed mount did not enter sleeping state.");
        }
        if (modular is not null)
        {
            // Exercise the native mount and unmount path with a real Modular Beds seat.
            var log = (CalendarSleepTimeline)sessionType.GetProperty("SleepTimeline")!.GetValue(session)!;
            var outside = EnvironmentSample.Neutral with { AirTemperatureC = 6, RadiantTemperatureC = 6 };
            Set("Environment", outside);
            Set("Framework", FrameworkState.Create(player.PlayerUID) with { Fatigue = .75 });
            Set("Kernel", new SimulationKernel(BodyProfile.Default));
            Pressure(.8);
            log.Reset(false, 1);
            Mount();
            Call("ProjectSleep");
            var modularSnapshot = (BedRestSnapshot)serverType.GetMethod("ProjectBedRest", Flags)!.Invoke(server, [session])!;
            var startHours = hours;
            hours += .1;
            entity.TryUnmount();
            var intervals = log.Consume(startHours, hours + .1);
            Require(intervals.Count == 2 && intervals[0].Sleeping && !intervals[1].Sleeping
                && intervals[1].Surface.InsulationClo == 0, "Mounted bedding persisted after waking.");
            var surface = intervals[0].Surface;
            Require(surface == BedRestProperties.Surface(modular.Block, modular) && surface.InsulationClo > 1,
                "Native sleep callback did not capture the fitted topper and cover.");
            var modularText = BedRestText.DescribeSurface(surface, new ServerSnapshot { BedRest = modularSnapshot });
            Require(modularText.Contains("床铺御寒") && modularText.Contains("透气") && modularText.Contains("疾病恢复"), modularText);
            var expected = BedRestProperties.Evaluate(outside, 0, false, false, 0, 0, 0).WithBedding(surface).Quality(surface.Quality);
            Require(modularText.Contains($"质量 {expected * 100:0}%"), modularText);
            serverType.GetField("settings", Flags)!.SetValue(server, new Seraph.Application.SettingsAuthority(new() { Mode = "shadow" }));
            Require((bool)serverType.GetMethod("SettleCalendarPeriod", Flags)!.Invoke(server, [session, intervals[0]])!,
                "Modular sleep settlement failed.");
            var settled = (FrameworkState)sessionType.GetProperty("Framework")!.GetValue(session)!;
            Require(Math.Abs(settled.SleepEfficiency - expected) < 1e-8 && settled.Fatigue < .75
                && ReferenceEquals(sessionType.GetProperty("Environment")!.GetValue(session), outside),
                $"Preview and settled recovery differ or ambient data changed: {expected} vs {settled.SleepEfficiency}.");
            Console.WriteLine("PASS original double seat, server mount, preview, accelerated recovery and wake");
            return;
        }
        CheckComfort();
        Set("Environment", EnvironmentSample.Neutral with { WaterImmersionFraction = .1 });
        Pressure(.9);
        tired.Tiredness = 12;
        Require(!bed.OnBlockInteractStart(world, player, selection), "Submerged player entered a bed.");
        Set("Environment", EnvironmentSample.Neutral);
        // Sleep pressure/fatigue own sleepiness. Debt is separate and must not gate
        // sleep. A bed click can precede the next server tick that normally syncs it.
        Set("Framework", FrameworkState.Create(player.PlayerUID) with { Fatigue = 1, SleepDebt = .33 });
        sessionType.GetProperty("State")!.SetValue(session, BodyState.Create() with { SleepPressure = 1 });
        entity.WatchedAttributes.SetInt(Seraph.World.BedRestProperties.AdmissionAttribute, 0);
        tired.Tiredness = 0;
        Require(bed.OnBlockInteractStart(world, player, selection),
            "Full fatigue/sleep pressure and 33% debt were rejected by a stale vanilla gate.");
        while (tasks.TryDequeue(out var task)) task();
        Require(tired.IsSleeping && entity.MountedOn == bedEntity, "Synchronous bed admission did not enter sleep.");
        entity.TryUnmount();
        ClientAdmission((BedRestSnapshot)serverType.GetMethod("ProjectBedRest", Flags)!.Invoke(server, [session])!,
            claims, accessor, config);
        foreach (var pressure in new[] { 0d, .8 })
        {
            Set("Framework", FrameworkState.Create(player.PlayerUID) with { Fatigue = 0, SleepDebt = 0 });
            Pressure(pressure);
            tired.Tiredness = 0;
            Require(bed.OnBlockInteractStart(world, player, selection), "Rested player could not use a bed.");
            while (tasks.TryDequeue(out var task)) task();
            Require(tired.IsSleeping && entity.MountedOn == bedEntity && tired.Tiredness == 0,
                "Bed entry required or fabricated native tiredness.");
            hours += .5;
            typeof(BlockEntityBed).GetMethod("RestPlayer", Flags)!.Invoke(bedEntity, [.2f]);
            Require(tired.IsSleeping && tired.Tiredness == 0, "Vanilla timer interrupted shared sleep.");
            bed.Attributes = JsonObject.FromJson("{\"sleepEfficiency\":0.36}");
            Set("Environment", EnvironmentSample.Neutral with { AirTemperatureC = -80 });
            Call("ProjectSleep");
            Require(tired.IsSleeping && ReferenceEquals(entity.MountedOn, bedEntity),
                "A valid low-quality bed woke its sleeper before the server could count the sleep vote.");
            bed.Attributes = JsonObject.FromJson("{\"sleepEfficiency\":0.79166666}");
            Set("Environment", EnvironmentSample.Neutral with { RainFilmInflowKgPerSecond = .001 });
            Call("ProjectSleep");
            Require(tired.IsSleeping && player.SentMessages[^1].Contains("淋雨"), "Rain interrupted sleep or failed to warn.");
            entity.TryUnmount();
            Mount();
            Call("ProjectSleep");
            Require(tired.IsSleeping, "Rain blocked sleep while waiting for the group.");
            entity.TryUnmount();
            Set("Environment", EnvironmentSample.Neutral);
        }
        Set("Environment", EnvironmentSample.Neutral with { DampSkin = true, AirTemperatureC = 5 });
        Set("SleepLight", 31);
        Pressure(.25);
        Mount();
        Call("ProjectSleep");
        Require(tired.IsSleeping && player.SentMessages[^1].Contains("潮湿") && player.SentMessages[^1].Contains("光照")
            && player.SentMessages[^1].Contains("过冷"), "Damp, bright bed failed to admit sleep or explain quality.");
        var messages = player.SentMessages.Count;
        Call("ProjectSleep");
        Require(player.SentMessages.Count == messages, "Sleep notice repeated on a steady tick.");
        entity.TryUnmount();
        Set("Environment", EnvironmentSample.Neutral);
        Set("SleepLight", 0);
        Pressure(.8);
        tired.Tiredness = 24;
        serverType.GetMethod("RestoreNativeTiredness", Flags)!.Invoke(server, [session]);
        Require(tired.Tiredness == 12, "Legacy projected tiredness was not bounded to the native day.");
        var timeline = (CalendarSleepTimeline)sessionType.GetProperty("SleepTimeline")!.GetValue(session)!;
        timeline.Reset(false, 1);
        var start = hours;
        hours += .1; Mount();
        hours += .5; entity.TryUnmount();
        hours += .2;
        var periods = timeline.Consume(start, hours);
        Require(periods.Count == 3 && !periods[0].Sleeping && periods[1].Sleeping && !periods[2].Sleeping
            && Math.Abs(periods[1].Hours - .5) < 1e-9 && periods[1].BedQuality > .98,
            "Native sleep/wake hooks lost the interval or bed quality after unmount.");
        NativeSleepClockChecks.Acceleration(config, entity);

        var describe = mod.GetType("Seraph.Client.BedRestText", true)!.GetMethod("Describe", Flags)!;
        var snapshot = new ServerSnapshot { SleepPressure = .8, BedRest = new() {
            EnvironmentEfficiency = 1, PressureRecoveryPerGameHour = .125, FatigueRecoveryPerGameHour = .125
        } };
        var text = (string)describe.Invoke(null, [bed, snapshot])!;
        var hay = new BlockBed { Code = new("game:bed-hay-head-north"), Attributes = JsonObject.FromJson("{\"sleepEfficiency\":0.58333333}") };
        var slower = (string)describe.Invoke(null, [hay, snapshot])!;
        Require(text.Contains("12.4点") && text.Contains("基础舒适度") && text != slower,
            "Localized bed recovery tooltip does not use the actual bed/time constants.");
        sessionType.GetProperty("Environment")!.SetValue(session, EnvironmentSample.Neutral);
        var rest = serverType.GetMethod("ProjectBedRest", Flags)!.Invoke(server, [session]);
        Require(rest is BedRestSnapshot { EnvironmentEfficiency: > 0, PressureRecoveryPerGameHour: > 0, FatigueRecoveryPerGameHour: > 0 },
            "Server snapshot omitted authoritative bed recovery parameters.");
        Pressure(.8);
        var preview = (string)describe.Invoke(null, [bed, new ServerSnapshot { BedRest = (BedRestSnapshot)rest! }])!;
        Require(preview.Contains("疾病恢复") && preview.Contains("过滤"), "Missing sleep benefit preview.");
        var healthy = (BodyState)sessionType.GetProperty("State")!.GetValue(session)!;
        var dehydrated = healthy with { BodyWaterL = BodyProfile.Default.ReferenceBodyWaterL - 6.1 };
        sessionType.GetProperty("State")!.SetValue(session, dehydrated);
        Mount();
        serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
        Require(tired.IsSleeping && ReferenceEquals(entity.MountedOn, bedEntity),
            "Existing dehydration must not block bed rest or time acceleration.");
        Require(player.IngameErrors.Count == 1 && player.IngameErrors[0] == ("vsslssmod-sleep-danger", "当前身体处于危险中，不建议睡觉"), "Entering a dangerous sleep did not notify the player.");
        serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
        Require(player.IngameErrors.Count == 1, "Persistent sleep danger spammed the player every tick.");
        var prepare = serverType.GetMethod("PrepareStepInputs", Flags)!;
        var inputs = (Seraph.Core.Simulation.StepInputs)prepare.Invoke(server, [session,
            sessionType.GetProperty("Framework")!.GetValue(session), dehydrated, true, new SleepSurface(.99), 0d, 8d])!;
        var seatedInputs = (Seraph.Core.Simulation.StepInputs)prepare.Invoke(server, [session,
            sessionType.GetProperty("Framework")!.GetValue(session), dehydrated, false, new SleepSurface(.99), 0d, 8d])!;
        Require(inputs.SleepPressureRecoverySeconds == 14400 && seatedInputs.SleepPressureRecoverySeconds == 28800
            && rest is BedRestSnapshot { PressureRecoveryPerGameHour: .25 },
            "Bed recovery and its tooltip diverged, or bed pacing leaked into K/seated rest.");
        var kernel = new Seraph.Core.Simulation.SimulationKernel(BodyProfile.Default);
        var recovery = kernel.Advance(dehydrated, EnvironmentSample.Neutral, inputs, 8);
        Require(recovery.Accepted && recovery.State.SleepPressure < dehydrated.SleepPressure,
            "Ordinary unaccelerated bed rest no longer recovers sleep pressure.");
        entity.TryUnmount();

        sessionType.GetProperty("State")!.SetValue(session, healthy);
        Mount();
        Require(tired.IsSleeping,
            "Healthy bed sleep cannot accelerate time.");
        sessionType.GetProperty("State")!.SetValue(session, dehydrated);
        serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
        Require(tired.IsSleeping && entity.MountedOn is not null
            && player.IngameErrors.Count == 2, "New danger must notify without stopping sleep or acceleration.");
        sessionType.GetProperty("State")!.SetValue(session, dehydrated with { CoreTemperatureC = 39.5 });
        serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
        Require(tired.IsSleeping && player.IngameErrors.Count == 3 && player.IngameErrors[^1].Message == "当前身体处于危险中，不建议睡觉",
            "An additional danger during an already dangerous sleep was not reported.");
        entity.TryUnmount();
        foreach (var risk in new[] { healthy with { CoreTemperatureC = 35 }, healthy with { CoreTemperatureC = 39 },
            healthy with { RbcVolumeL = healthy.RbcVolumeL * .5 } })
        {
            sessionType.GetProperty("State")!.SetValue(session, risk);
            Mount();
            serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
            Require(tired.IsSleeping && entity.MountedOn is not null,
                "Thermal danger or blood loss blocked sleeping/time acceleration.");
            entity.TryUnmount();
        }
        sessionType.GetProperty("State")!.SetValue(session, healthy);
        var oxygen = new TreeAttribute(); oxygen.SetBool("hasair", false);
        entity.WatchedAttributes.SetAttribute("oxygen", oxygen);
        Mount();
        serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);
        Require(tired.IsSleeping && player.IngameErrors[^1].Message == "当前身体处于危险中，不建议睡觉", "Air danger failed to warn or blocked acceleration.");
        Pressure(.12);
        Require(tired.IsSleeping && entity.MountedOn is not null, "Custom 12% pressure still overrides native sleep.");
        entity.TryUnmount();
        entity.WatchedAttributes.RemoveAttribute("oxygen");
        sessionType.GetProperty("State")!.SetValue(session, dehydrated);
        serverType.GetMethod("ProjectSleep", Flags)!.Invoke(server, [session]);

        entity.OnGround = true;
        Set("LastDt", .25);
        Set("GroundComfort", .58);
        Pressure(0);
        Call("ToggleClosedEyeRest");
        void WaitForSleep(int ticks)
        {
            for (var i = 0; i < ticks; i++) { Call("ValidateClosedEyeRest"); Call("ProjectSleep"); }
        }
        WaitForSleep(11);
        Require(!tired.IsSleeping, "K skipped settling time.");
        WaitForSleep(1);
        Require(tired.IsSleeping && entity.MountedOn is null, "K never became ground sleep.");
        typeof(EntityBehaviorTiredness).GetMethod("SlowTick", Flags)!.Invoke(tired, [3f]);
        Require(tired.IsSleeping, "Native unmounted cleanup ended K sleep.");
        player.ConnectionState = EnumClientState.Playing;
        var sleepers = new ModSleeping();
        typeof(ModSleeping).GetField("sapi", Flags)!.SetValue(sleepers, api);
        Require(sleepers.AreAllPlayersSleeping(), "Ground sleep excluded from native world acceleration.");
        var otherEntity = new BedPlayer { Alive = true };
        typeof(Entity).GetProperty("Properties")!.SetValue(otherEntity, new EntityProperties { Server = new EntityServerProperties([], new()) });
        otherEntity.World = world;
        var other = FixturePlayer.Make(otherEntity, null!, "other");
        other.WorldData = player.WorldData;
        other.ConnectionState = EnumClientState.Playing;
        online = [player, other];
        Require(!sleepers.AreAllPlayersSleeping(), "An awake player failed to block world acceleration.");
        online = [player];
        Call("ToggleClosedEyeRest");
        Require(!tired.IsSleeping && !sleepers.AreAllPlayersSleeping(), "K failed to end native sleep.");
        Call("ToggleClosedEyeRest");
        WaitForSleep(12);
        Set("Environment", EnvironmentSample.Neutral with { WaterImmersionFraction = .1 });
        WaitForSleep(1);
        Require(tired.IsSleeping && player.SentMessages[^1].Contains("浸水"), "Immersion interrupted sleep or failed to warn.");
        Call("ToggleClosedEyeRest");
        Call("ToggleClosedEyeRest");
        WaitForSleep(12);
        Require(!tired.IsSleeping, "K started sleep in water.");
        Call("ToggleClosedEyeRest");
        Set("Environment", EnvironmentSample.Neutral);
        Pressure(.25);
        Set("GroundComfort", .22);
        Set("SleepLight", 31);
        Call("ToggleClosedEyeRest");
        WaitForSleep(16);
        Require(tired.IsSleeping && player.SentMessages[^1].Contains("偏低"), "Sunlit gravel prevented sleep or lacked warning.");
        Set("SleepLight", 0);
        WaitForSleep(12);
        Require(tired.IsSleeping, "A very tired player cannot fall asleep on gravel in the dark.");
        Set("SleepLight", 31);
        WaitForSleep(1);
        Require(tired.IsSleeping, "Valid low-quality sleep was interrupted below the 30% quality floor.");
        Call("ClearClosedEyeRest");
        Set("SleepLight", 0);
        entity.ServerControls.FloorSitting = true;
        Call("ToggleClosedEyeRest");
        WaitForSleep(16);
        Require(!tired.IsSleeping, "Seated K rest should never accelerate time.");
        Call("ToggleClosedEyeRest");
        entity.ServerControls.FloorSitting = false;
        serverType.GetField("sleepClock", Flags)!.SetValue(server, sleepers);
        var channel = Proxy<IServerNetworkChannel>((m, _) => m.Name == "BroadcastPacket" ? null : throw new Exception(m.Name));
        typeof(ModSleeping).GetField("serverChannel", Flags)!.SetValue(sleepers, channel);
        bool CanBoost()
        {
            typeof(ModSleeping).GetMethod("ServerSlowTick", Flags)!.Invoke(sleepers, [.2f]);
            return sleepers.AllSleeping;
        }
        void Advance(double delta)
        {
            CanBoost();
            hours += delta;
            serverType.GetMethod("AdvanceSharedSleep", Flags)!.Invoke(server, [delta]);
        }
        // Start just before dawn with no sleep need. Waiting and waking early are voluntary.
        hours = 29.875;
        Pressure(0);
        Mount();
        Advance(.25);
        Pressure(0);
        Require(tired.IsSleeping, "Dawn or full recovery interrupted a late sleeper.");
        Advance(6);
        entity.TryUnmount();
        Advance(24);
        Set("GroundComfort", .58);
        Set("Environment", EnvironmentSample.Neutral with { RainFilmInflowKgPerSecond = .001 });
        Call("ToggleClosedEyeRest");
        WaitForSleep(12);
        Advance(7.75);
        Require(tired.IsSleeping, "A new daytime sleep inherited the previous round or rain prevented K.");
        Advance(.25);
        Require(!tired.IsSleeping && player.SentMessages[^1].Contains("8 小时"), "Daytime K sleep failed to end.");

        Mount();
        Advance(2);
        Require(!CanBoost() && sleepers.AreAllPlayersSleeping() && tired.IsSleeping,
            "World quota did not stop acceleration while preserving sleep.");
        Advance(1);
        Require(!sleepers.AllSleeping && tired.IsSleeping && player.SentMessages[^1].Contains("额度"),
            "Normal-speed rest or quota notice failed.");
        entity.TryUnmount();
        Advance(24);

        Mount();
        Require(CanBoost(), "Idle day did not restore the native vote.");
        hours += .25;
        entity.TryUnmount();
        Require(!CanBoost(), "Early manual wake did not end acceleration.");
        var allowance = (Seraph.Server.SleepAllowance)serverType.GetField("sleepAllowance", Flags)!.GetValue(server)!;
        Require(allowance.Remaining == 9.75, "Short boost between physiology ticks escaped the quota.");
        serverType.GetMethod("ApplyTea", Flags)!.Invoke(server, [entity, .25f, "fine"]);
        var tea = (FrameworkState)sessionType.GetProperty("Framework")!.GetValue(session)!;
        Require(tea.TeaUntilBioSeconds == 7200 && player.SentMessages[^1].Contains("提神"), "Consumed tea did not reach the server.");
        Pressure(.95);
        var eyePressure = (double)serverType.GetMethod("EyePressure", Flags)!.Invoke(server, [session])!;
        Require(Math.Abs(eyePressure - .87) < 1e-9 && ((BodyState)sessionType.GetProperty("State")!.GetValue(session)!).SleepPressure == .95,
            "Tea failed to separate visual and biological pressure.");

        otherEntity.Api = api;
        otherEntity.OnGround = true;
        otherEntity.WatchedAttributes.SetString("playerUID", other.PlayerUID);
        otherEntity.WatchedAttributes.SetAttribute("tiredness", new TreeAttribute());
        var otherTired = new EntityBehaviorTiredness(otherEntity);
        otherEntity.SidedProperties.Behaviors.Add(otherTired);
        var otherSession = Activator.CreateInstance(sessionType, Flags, null, [other], null)!;
        ((IDictionary)serverType.GetField("sessions", Flags)!.GetValue(server)!).Add(other.PlayerUID, otherSession);
        void OtherSet(string name, object value) => sessionType.GetProperty(name)!.SetValue(otherSession, value);
        void OtherCall(string method) => serverType.GetMethod(method, Flags)!.Invoke(server, [otherSession]);
        OtherSet("LastDt", .25);
        OtherSet("LastGoodSampleSeconds", 1d);
        OtherSet("GroundComfort", .22);
        OtherSet("Environment", EnvironmentSample.Neutral);
        OtherSet("State", healthy with { SleepPressure = .9 });
        online = [player, other];
        Set("Environment", EnvironmentSample.Neutral);
        Advance(45);
        Pressure(0);
        Mount();
        var beforeWaiting = player.SentMessages.Count;
        Advance(8);
        Advance(1);
        Require(player.SentMessages.Skip(beforeWaiting).Count(m => m.Contains("等待其他玩家")) == 1,
            "Missing or repeated waiting notification.");
        typeof(BlockEntityBed).GetMethod("RestPlayer", Flags)!.Invoke(bedEntity, [.2f]);
        Call("ProjectSleep");
        Require(tired.IsSleeping && !sleepers.AllSleeping, "Waiting consumed the group's time.");
        OtherCall("ToggleClosedEyeRest");
        for (int i = 0; i < 12; i++) OtherCall("ProjectSleep");
        Advance(3);
        Require(player.SentMessages[^1].Contains("全员已入睡"), "No acceleration notice for a waiting player.");
        Require(sleepers.AllSleeping && tired.IsSleeping && otherTired.IsSleeping, "Mixed bed and K sleep did not accelerate.");
        entity.TryUnmount();
        Advance(5);
        Require(otherTired.IsSleeping && !sleepers.AllSleeping, "Leaving the bed ended a teammate's sleep.");
        Mount();
        Advance(4.75);
        Set("Environment", EnvironmentSample.Neutral with { RainFilmInflowKgPerSecond = .001 });
        OtherSet("Environment", EnvironmentSample.Neutral with { WaterImmersionFraction = .5 });
        otherEntity.Swimming = true;
        otherEntity.OnGround = false;
        OtherSet("GroundComfort", 0d);
        var prior = player.SentMessages.Count;
        var otherPrior = other.SentMessages.Count;
        for (int i = 0; i < 3; i++)
        {
            Call("ProjectSleep");
            OtherCall("ValidateClosedEyeRest");
            OtherCall("ProjectSleep");
        }
        Require(sleepers.AreAllPlayersSleeping()
            && player.SentMessages.Skip(prior).Count(m => m.Contains("正在淋雨")) == 1
            && other.SentMessages.Skip(otherPrior).Count(m => m.Contains("睡眠中浸水")) == 1,
            "Wetness interrupted mixed sleep or repeated a warning.");
        Advance(.25);
        Require(entity.MountedOn is null && !tired.IsSleeping && !otherTired.IsSleeping && !sleepers.AreAllPlayersSleeping()
            && player.SentMessages[^1].Contains("8 小时") && other.SentMessages[^1].Contains("8 小时"),
            "The group failed to wake together after eight shared hours.");
        online = [player];
        Set("Environment", EnvironmentSample.Neutral);
        Console.WriteLine("PASS zero need, daytime K, dawn, staggered bed/K sleep, pause, resume, wet warnings and shared wake");
        Set("State", dehydrated);
        mode = EnumGameMode.Creative;
        Call("ProjectSleep");
        var creativeRest = serverType.GetMethod("ProjectBedRest", Flags)!.Invoke(server, [session]);
        Require(creativeRest is BedRestSnapshot { PressureRecoveryPerGameHour: > 0, SleepAdmission: (int)SleepAdmission.Vanilla },
            "Creative bed preview must preserve vanilla admission.");
        Mount();
        Require(tired.IsSleeping,
            "Frozen survival physiology interrupted creative mode's native sleep.");
        entity.TryUnmount();
        Require(ReferenceEquals(sessionType.GetProperty("State")!.GetValue(session), dehydrated),
            "Creative bed projection mutated stored physiology.");
        mode = EnumGameMode.Survival;
        NativeSleepClockChecks.Settlement(serverType, server, sessionType, session);
        Console.WriteLine("PASS native bed duration/admission, sleep boundaries, danger warnings and complete calendar settlement");
    }

    private static void CheckComfort()
    {
        var order = new[] { EnumBlockMaterial.Cloth, EnumBlockMaterial.Soil, EnumBlockMaterial.Sand,
            EnumBlockMaterial.Wood, EnumBlockMaterial.Glass, EnumBlockMaterial.Stone, EnumBlockMaterial.Gravel, EnumBlockMaterial.Ice };
        var surfaces = order.Select(material => BedRestProperties.Ground(new Block { BlockMaterial = material })).ToArray();
        Require(surfaces.Zip(surfaces.Skip(1)).All(pair => pair.First > pair.Second), "Ground comfort order changed.");
        var neutral = EnvironmentSample.Neutral;
        double Comfort(EnvironmentSample e) => BedRestProperties.Evaluate(e, 0, false, false, 0, 0, 0).Efficiency;
        Require(Comfort(neutral) == 1 && Comfort(neutral with { AirTemperatureC = -5 }) < 1
            && Comfort(neutral with { AirTemperatureC = -80 }) >= .30
            && BedRestProperties.SleepEfficiency(.01) == .30
            && Comfort(neutral with { AirTemperatureC = 40 }) < 1
            && Comfort(neutral with { AbsorbedSolarPowerW = 100 }) < 1
            && Comfort(neutral with { DampSkin = true }) < 1
            && Comfort(neutral with { RainFilmInflowKgPerSecond = .001 }) is > 0 and < 1
            && Comfort(neutral with { WaterImmersionFraction = .01 }) == 0,
            "Thermal comfort, solar gain or wetness failed.");
        EnvironmentSample At(double c) => neutral with { AirTemperatureC = c, RadiantTemperatureC = c };
        var heat = At(36);
        var dry = heat with { DampSkin = true, RelativeHumidity = .2, WindSpeedMps = 1 };
        var humid = dry with { RelativeHumidity = .95 };
        Require(Comfort(At(16)) == 1 && Comfort(At(28)) == 1 && Comfort(At(15)) < 1 && Comfort(At(29)) < 1
            && Comfort(dry) > Comfort(humid) && Comfort(dry) > Comfort(dry with { DampSkin = false })
            && Comfort(heat with { WindSpeedMps = 2 }) > Comfort(heat), "Comfort band or evaporative cooling failed.");
        var coolBath = Sanitation.BathCooling(18);
        var cooled = BedRestProperties.Evaluate(heat, 0, false, false, 0, 0, 0, bathCooling: coolBath);
        var bathing = FrameworkState.Create("bath") with { BathCoolingC = coolBath };
        Require(coolBath == 3 && Sanitation.BathCooling(35) == 0 && Sanitation.BathCooling(4) == 0
            && cooled.Efficiency > Comfort(heat) && cooled.Factors.HasFlag(SleepFactors.Bath)
            && Sanitation.Advance(bathing, new SanitationContext(), 8).BathCoolingC < coolBath, "Bath cooling failed.");
        var body = BodyState.Create() with { SleepPressure = .85 };
        var frame = FrameworkState.Create("sleep") with { Fatigue = .8, SleepDebt = .5 };
        var kernel = new FrameworkKernel();
        FrameworkState Step(bool sleeping, double quality) => kernel.Advance(frame, body, BodyProfile.Default,
            neutral, new ActivityContext(0, sleeping, !sleeping, false, false, 1, true) { SleepQuality = quality }, 8).State;
        var good = Step(true, .95);
        var poor = Step(true, .25);
        Require(good.SleepDebt < poor.SleepDebt && poor.SleepDebt < frame.SleepDebt && good.Fatigue < poor.Fatigue
            && Step(false, 0).SleepDebt > frame.SleepDebt, "Sleep debt or fatigue ignored sleep quality.");
        Console.WriteLine("PASS material ranking, thermal comfort, sunlight, wetness, sleep debt and quality");
    }

    private static void Require(bool condition, string reason) { if (!condition) throw new Exception(reason); }
}
