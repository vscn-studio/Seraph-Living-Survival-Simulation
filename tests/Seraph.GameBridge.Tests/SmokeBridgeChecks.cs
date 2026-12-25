using System.Collections;
using System.Reflection;
using Seraph;
using Seraph.Application;
using Seraph.Core.Framework;
using Seraph.Core.State;
using Seraph.Server;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

internal static class SmokeBridgeChecks
{
    internal static void Run()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        T Proxy<T>(System.Func<MethodInfo, object?[]?, object?> f) => (T)RoutingProxy.Make(typeof(T), f);
        void Require(bool c, string why) { if (!c) throw new Exception(why); }
        Require(ServerCoordinator.EquipmentProtection("clothes-face-leather-reinforced-mask") == .60
            && ServerCoordinator.EquipmentProtection("clothes-shoulder-blacksmith-apron") == 0
            && ServerCoordinator.EquipmentProtection("clothes-shoulder-miner") == 0
            && ServerCoordinator.EquipmentProtection("clothes-face-surgeon") == .35
            && ServerCoordinator.EquipmentProtection("clothes-face-hunter-mask") == .35
            && ServerCoordinator.EquipmentProtection("respirator-filtered") == .35, "Fume equipment mismatch");
        var mod = typeof(SeraphModSystem).Assembly;
        var adapterType = mod.GetType("Seraph.Server.MeasuredSmokeAdapter", true)!;
        var source = new RealSmoke.ModSystem();
        var loader = Proxy<IModLoader>((m, _) => m.Name == "get_Systems" ? new ModSystem[] { source } : null);
        long now = 0;
        var entity = new EntityPlayer { Alive = true }; entity.Pos.SetPos(12, 60, 34);
        entity.WatchedAttributes.SetString("playerUID", "fixture-player");
        entity.LocalEyePos.Set(0, 1.6, 0);
        var player = FixturePlayer.Make(entity, Proxy<IPlayerInventoryManager>((_, _) => null));
        player.WorldData = Proxy<IWorldPlayerData>((m, _) => m.Name == "get_CurrentGameMode" ? EnumGameMode.Survival : null);
        var ground = new Block { Code = new("game:stone-granite"), BlockMaterial = EnumBlockMaterial.Stone };
        var blocks = Proxy<IBlockAccessor>((m, _) => m.Name switch { "GetBlock" => ground, "GetLightLevel" => 13, _ => null });
        var world = Proxy<IServerWorldAccessor>((m, _) => m.Name switch {
            "get_ElapsedMilliseconds" => now, "PlayerByUid" => player, "get_BlockAccessor" => blocks, _ => null });
        entity.World = world;
        var logger = Proxy<ILogger>((_, _) => null);
        var api = Proxy<ICoreServerAPI>((m, _) => m.Name switch { "get_ModLoader" => loader, "get_World" => world, "get_Logger" => logger, _ => null });
        entity.Api = api;
        using var adapter = (IDisposable)Activator.CreateInstance(adapterType, flags, null, [api], null)!;
        object? Call(string name, params object?[] values) => adapterType.GetMethod(name, flags)!.Invoke(adapter, values);
        var args = new object?[] { entity, 0d };
        Require((bool)Call("TrySample", args)! && (double)args[1]! == 1, "Relative smoke amount adapter failed");
        Require(Math.Abs(source.SmokeController.LastCenter.Y - 61.6) < 1e-8, "Smoke sampled at feet instead of eyes");
        Require(entity.Pos.Y == 60, "Eye query mutated native position");
        Call("Ownership", entity, true);
        var scent = new SmokeScent.SmokeScentMod { Entity = entity };
        scent.TickFirepitSmoke(.5f); Require(scent.Drains == 0, "Measured firepit smoke paid saturation twice");
        scent.TickFoulFumes(entity); Require(scent.Drains == 1, "Unrelated fumes drain was suppressed");
        now = 501; scent.TickFirepitSmoke(.5f); Require(scent.Drains == 2, "Expired ownership suppressed fallback");
        Call("Ownership", entity, true); scent.ThrowInFirepit = true;
        try { scent.TickFirepitSmoke(.5f); } catch (InvalidOperationException) { }
        scent.TickFoulFumes(entity); Require(scent.Drains == 3, "Firepit exception leaked scoped suppression");
        scent.ThrowInFirepit = false;
        entity.Pos.Dimension = 1;
        Require(!(bool)Call("TrySample", args)!, "Unsupported smoke dimension accepted");
        scent.TickFirepitSmoke(.5f); Require(scent.Drains == 4, "Unsupported dimension lost native penalty");
        entity.Pos.Dimension = 0;
        var serverType = mod.GetType("Seraph.Server.ServerCoordinator", true)!;
        var server = Activator.CreateInstance(serverType, [api])!;
        var sessionType = serverType.GetNestedType("Session", flags)!;
        var session = Activator.CreateInstance(sessionType, flags, null, [player], null)!;
        ((IDictionary)serverType.GetField("sessions", flags)!.GetValue(server)!).Add(player.PlayerUID, session);
        serverType.GetField("smoke", flags)!.SetValue(server, adapter);
        serverType.GetField("capabilities", flags)!.SetValue(server, CapabilityRegistry.Create(new(), []));
        var tick = serverType.GetMethod("TickSmoke", flags)!;
        FrameworkState Frame() => (FrameworkState)sessionType.GetProperty("Framework")!.GetValue(session)!;
        double Value(string name) => (double)sessionType.GetField(name, flags)!.GetValue(session)!;
        void Advance(int steps)
        {
            for (var i = 0; i < steps; i++) { now += 250; tick.Invoke(server, [session, true, .25d]); }
        }
        Advance(120);
        Require(Value("SmokeExposureSeconds") == 30, "Early smoke penalty");
        Advance(120);
        Require(Math.Abs(Frame().SmokeDose - 60) < 1e-8, "Dose charged calendar time or missed actual active seconds");
        for (var i = 0; i < 10; i++) tick.Invoke(server, [session, false, .25d]);
        Require(Frame().SmokeDose == 60, "Inactive physiology accumulated dose");
        source.SmokeController.Amount = 0;
        for (var i = 0; i < 720; i++) { now += 250; tick.Invoke(server, [session, true, .25d]); }
        Require(Math.Abs(Frame().SmokeDose - 30) < 1e-7, "Clean-air half-life diverged in coordinator");
        Require(Value("SmokeExposureSeconds") == 0, "Smoke exposure did not recede");
        source.SmokeController.Amount = 8;
        Advance(359);
        Require(Value("SmokeExposureSeconds") == 89.75, "Smoke duration drift");
        Advance(1);
        Require(Value("SmokeExposureSeconds") == 90 && Frame().SmokeDose > 30, "Missing respiratory dose");
        source.SmokeController.Amount = 0;
        sessionType.GetProperty("Framework")!.SetValue(session, Frame() with { SmokeDose = 30 });
        CheckSanitationSampling(serverType, server, sessionType, session);
        var settle = serverType.GetMethod("SettleSmokeInjury", flags)!;
        var pendingDamage = sessionType.GetField("SmokeDamageThisTick", flags)!;
        var clinicalDamage = sessionType.GetField("ClinicalDamageThisTick", flags)!;
        var health = Frame().Vitals.Health;
        pendingDamage.SetValue(session, .25d); clinicalDamage.SetValue(session, .1d);
        settle.Invoke(server, [session]);
        Require(Math.Abs(Frame().Vitals.Health - (health - .15)) < 1e-8, "Smoke duplicated accepted clinical injury");
        settle.Invoke(server, [session]);
        Require(Math.Abs(Frame().Vitals.Health - (health - .15)) < 1e-8, "Smoke injury replayed");
        pendingDamage.SetValue(session, .25d); clinicalDamage.SetValue(session, 1d);
        settle.Invoke(server, [session]);
        Require(Math.Abs(Frame().Vitals.Health - (health - .15)) < 1e-8, "Accelerated calendar amplified smoke injury");
        sessionType.GetProperty("Framework")!.SetValue(session, Frame() with { Downed = new() { Active = true } });
        pendingDamage.SetValue(session, .25d); clinicalDamage.SetValue(session, 0d);
        settle.Invoke(server, [session]);
        Require(Math.Abs(Frame().Vitals.Health - (health - .15)) < 1e-8, "Smoke bypassed external downed floor");
        source.SmokeController.Fail = true;
        tick.Invoke(server, [session, true, .25d]);
        Require(!(bool)adapterType.GetProperty("Ready", flags)!.GetValue(adapter)! && Math.Abs(Frame().SmokeDose - 30) < 1e-7,
            "Failed source charged dose or invented clean air");
        scent.TickFirepitSmoke(.5f); Require(scent.Drains == 5, "Adapter failure removed fallback penalty");
        Console.WriteLine("PASS measured smoke eyes/relative units, real-time dose, clean-air half-life, accepted injury accounting/downed/replay, stale/dimension/fault fallback and scoped external drain ownership");
    }

    private static MicroclimateResult rawSanitationSample = null!;
    private static bool SupplyMicroclimate(ref MicroclimateResult? __result)
    {
        __result = rawSanitationSample;
        return false;
    }

    private static void CheckSanitationSampling(Type serverType, object server, Type sessionType, object session)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var harmony = new Harmony("seraph.tests.sanitation-sampling");
        harmony.Patch(AccessTools.Method(typeof(MicroclimateAdapter), nameof(MicroclimateAdapter.Sample)),
            prefix: new HarmonyMethod(typeof(SmokeBridgeChecks), nameof(SupplyMicroclimate)));
        try
        {
            // Exercise the real coordinator boundary with a stale regional smoke value.
            foreach (var (measured, valid, pathogens, expected) in new[] {
                (0d, true, 0d, 0d), (.2, true, 0d, 100d),
                (.2, false, 0d, 0d), (0d, true, .1, 50d) })
            {
                rawSanitationSample = new(new EnvironmentSample { AirPollution = .8, AirbornePathogens = pathogens },
                    false, 0, 0, 0, null, false);
                sessionType.GetField("SmokeConcentration", flags)!.SetValue(session, measured);
                sessionType.GetField("SmokeSampleValid", flags)!.SetValue(session, valid);
                sessionType.GetProperty("Sanitation")!.SetValue(session, new SanitationContext { PollutionPoints = 999 });
                serverType.GetMethod("Sample", flags)!.Invoke(server, [session]);
                var environment = (EnvironmentSample)sessionType.GetProperty("Environment")!.GetValue(session)!;
                if ((int)sessionType.GetProperty("SleepLight")!.GetValue(session)! != 13
                    || (double)sessionType.GetProperty("GroundComfort")!.GetValue(session)! != .30)
                    throw new Exception("Sleep light and stone ground did not follow the local sample.");
                var sanitation = (SanitationContext)sessionType.GetProperty("Sanitation")!.GetValue(session)!;
                if (sanitation.PollutionPoints != expected
                    || sanitation.PollutionPoints != 500 * (environment.AirPollution + environment.AirbornePathogens))
                    throw new Exception("Hygiene and panel pollution inputs diverged after environment sampling.");
                var before = new FrameworkState { Dirtiness = .531 };
                var after = Sanitation.Advance(before, sanitation, 8);
                if (Math.Abs(after.Dirtiness - (before.Dirtiness + expected * .00025 * 8 / 3600)) > 1e-12)
                    throw new Exception("Idle dirt gain did not follow the final pollution exposure.");
            }
        }
        finally { harmony.UnpatchAll(harmony.Id); }
        Console.WriteLine("PASS hygiene sampling matches final smoke: clean air, measured smoke, unavailable smoke and biological pollution");
    }
}

namespace RealSmoke
{
    public sealed class ModSystem : Vintagestory.API.Common.ModSystem
    {
        public TestController SmokeController { get; } = new();
    }
    public sealed class TestController
    {
        public int Amount = 8;
        public bool Fail;
        public Vec3d LastCenter = new();
        public int GetSmokeAmount<T>(in T region) where T : struct
        {
            if (Fail) throw new InvalidOperationException();
            LastCenter = ((Smoke.Simulation.SmokeQueryCylinder)(object)region).Center;
            return Amount;
        }
    }
}
namespace RealSmoke.Smoke.Simulation
{
    public readonly struct SmokeQueryCylinder
    {
        public readonly Vec3d Center;
        public SmokeQueryCylinder(Vec3d center, double horizontalRange, double verticalRange)
        {
            if (horizontalRange != .5 || verticalRange != .5) throw new Exception("Unexpected smoke query volume");
            Center = center;
        }
    }
}
namespace SmokeScent
{
    public sealed class SmokeScentMod
    {
        public int Drains;
        public bool ThrowInFirepit;
        public EntityPlayer Entity = null!;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void TickFirepitSmoke(float dt)
        { if (ThrowInFirepit) throw new InvalidOperationException(); DrainSaturation(Entity, dt); }
        public void TickFoulFumes(EntityPlayer entity) => DrainSaturation(entity, 1);
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void DrainSaturation(EntityPlayer entity, float amount) => Current!.Drains++;
        private static SmokeScentMod? Current;
        public SmokeScentMod() => Current = this;
    }
}
