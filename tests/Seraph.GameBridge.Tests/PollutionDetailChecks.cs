using System.Reflection;
using Seraph.Core.Framework;
using Seraph.Core.State;
using Seraph.Network;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

internal static class PollutionDetailChecks
{
    internal static void Run()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        void Check(bool condition, string why) { if (!condition) throw new Exception(why); }
        var now = 0L;
        var entity = new EntityPlayer { Alive = true };
        var player = FixturePlayer.Make(entity, null!);
        var world = (IServerWorldAccessor)RoutingProxy.Make(typeof(IServerWorldAccessor), (m, _) =>
            m.Name == "get_ElapsedMilliseconds" ? now : throw new Exception("Tooltip scanned world: " + m.Name));
        var api = (ICoreServerAPI)RoutingProxy.Make(typeof(ICoreServerAPI), (m, _) =>
            m.Name == "get_World" ? world : throw new Exception(m.Name));
        var server = new ServerCoordinator(api);
        var type = typeof(ServerCoordinator);
        var sessionType = type.GetNestedType("Session", BindingFlags.NonPublic)!;
        var session = Activator.CreateInstance(sessionType, flags, null, [player], null)!;
        void Set(string key, object value) => sessionType.GetProperty(key)!.SetValue(session, value);
        object Get(string key) => sessionType.GetProperty(key)!.GetValue(session)!;
        string Detail(string method, string key) => ((PanelMetric[])type.GetMethod(method, flags)!.Invoke(server, [session])!)
            .Single(m => m.Key == key).Detail;
        string Dirt() => (string)type.GetMethod("DirtinessDetail", flags)!.Invoke(server, [session])!;
        var frame = new FrameworkState { Dirtiness = .531 };
        Set("Framework", frame); Set("Environment", new EnvironmentSample());
        Set("PhysiologyAdvancing", true); Set("LastGoodSampleSeconds", 0d);
        Check(Dirt().Contains("无持续"), "Idle clean surroundings invented a dirt source.");
        Set("Sanitation", new SanitationContext { DirtyGround = true });
        Check(!Dirt().Contains("污秽地面"), "Standing on soil was reported as walking.");
        entity.ServerControls.Forward = true;
        Check(Dirt().Contains("污秽地面行走：+0.25"), "Ground source omitted its configured hourly rate.");
        entity.ServerControls.Forward = false;
        var environment = new EnvironmentSample { AirPollution = .2, AirbornePathogens = .1, EnvironmentalContamination = .7 };
        Set("Environment", environment); Set("Sanitation", new SanitationContext { PollutionPoints = 150 });
        Check(Dirt().Contains("空气污染：+2.5") && Dirt().Contains("粪污与腐败物空气污染：+1.25"), "Smoke and biological dirt were conflated.");
        Set("Framework", frame with { BathedRemainingGameHours = 24 });
        Check(Dirt().Contains("空气污染：+0.5") && Dirt().Contains("粪污与腐败物空气污染：+0.25") && Dirt().Contains("沐浴保护"),
            "Tooltip ignored bathing protection.");
        Set("Framework", frame); Set("Sanitation", new SanitationContext { Raining = true });
        Check(Dirt().Contains("雨水冲洗：-10"), "Rain cleaning source missing.");
        Set("Framework", frame with { Dirtiness = 0 });
        Check(Dirt().Contains("净变化：0"), "Rain reported a net loss below zero dirt.");
        Set("Framework", frame);
        Set("Sanitation", new SanitationContext { Raining = true, Immersed = true, WaterDirtiness = .1 });
        Check(Dirt().Contains("浸水清洗：-50") && !Dirt().Contains("雨水冲洗") && Dirt().Contains("下限：10%"),
            "Water cleaning double counted rain or lost its residue floor.");
        Set("Sanitation", new SanitationContext { Immersed = true, WaterDirtiness = .9, CarriesWaste = true });
        Check(Dirt().Contains("脏水接触：+0.6") && Dirt().Contains("最低80%"), "Dirty water or carried-waste floor missing.");
        Check(Dirt().Contains("净变化：0"), "Carried-waste floor was extrapolated as an hourly flow.");
        Set("PhysiologyAdvancing", false);
        Check(Dirt().Contains("暂停") && !Dirt().Contains("+0.6"), "Paused physiology showed an active dirt rate.");
        Set("PhysiologyAdvancing", true);
        var sample = new MicroclimateResult(environment with { AirPollution = .9 }, false, 0, 0, 0, null, false) {
            PollutionLoad = new(1, 2, 3, 100, 0), SoilPathogens = .7, RegionalAirbornePathogens = .1
        };
        var observation = new ServerCoordinator.PollutionObservation(sample, environment, true);
        Set("PollutionObservation", observation);
        var air = Detail("TemperatureMetrics", "airpollution");
        Check(air.Contains("20%") && !air.Contains("90%") && air.Contains("排放位置未追踪"),
            "Smoke tooltip reused the old source model or invented an emitter.");
        var local = Detail("TemperatureMetrics", "environmentalcontamination");
        Check(local.Contains("粪便与粪肥") && local.Contains("动物活动") && local.Contains("尸体与腐败物")
            && local.Contains("土壤病原残留：70%") && local.Contains("较高值") && local.Contains("粪污与腐败物空气污染：10%"),
            "Environmental tooltip lost active source classes or confused overlapping pollution totals.");
        Set("PollutionObservation", observation with { Adjustments = [new("addon:filter", -.2, -.1, -.1)] });
        Set("Environment", environment with { AirPollution = 0, EnvironmentalContamination = .6, AirbornePathogens = 0 });
        Check(Detail("TemperatureMetrics", "airpollution").Contains("addon:filter：-20"), "Accepted addon source lost its identity or sign.");
        Set("PollutionObservation", observation with { SmokeKnown = false });
        Check(Detail("TemperatureMetrics", "airpollution").Contains("读数不可用"), "Unknown smoke was described as measured clean air.");
        var record = type.GetMethod("RecordDirtEvent", flags)!;
        Set("Framework", frame with { Dirtiness = .3 });
        record.Invoke(server, [session, "bath", .531d]);
        Check(Dirt().Contains("洗澡：-23.1"), "Recent wash did not show its committed signed change.");
        for (var i = 0; i < 5; i++) record.Invoke(server, [session, "butchering", .275d]);
        Check(((System.Collections.ICollection)Get("DirtEvents")).Count == 4, "Recent dirt events grew without a bound.");
        now = 121000;
        var beforeRead = Get("Framework");
        Check(!Dirt().Contains("秒前") && Dirt().Contains("暂停")
            && Detail("TemperatureMetrics", "airpollution").Contains("等待"), "Stale events or samples remained current.");
        Check(ReferenceEquals(beforeRead, Get("Framework")), "Tooltip changed state.");
        Console.WriteLine("PASS dirt source rates, protection, water/rain exclusivity, committed events, cached pollution sources, addon attribution and stale readings");
    }
}
