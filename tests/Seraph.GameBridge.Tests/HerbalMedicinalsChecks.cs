using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Seraph.Core.Framework;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

internal static class HerbalMedicinalsChecks
{
    private sealed class Patient : EntityPlayer
    {
        internal double Healing, Poison;
        public override bool ReceiveDamage(DamageSource source, float damage)
        {
            if (source.Type == EnumDamageType.Heal) Healing += damage;
            else if (source.Type == EnumDamageType.Poison) Poison += damage;
            else throw new Exception("Unexpected damage type");
            return true;
        }
    }

    internal static void Run(string infusions, string medicinals)
    {
        static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
        static Assembly Load(ZipArchive zip, string name)
        {
            using var stream = zip.GetEntry(name)!.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return Assembly.Load(bytes.ToArray());
        }
        BedRestChecks.InitializeTranslations();
        using var support = ZipFile.OpenRead(infusions);
        using var package = ZipFile.OpenRead(medicinals);
        Load(support, "HerbalInfusions.dll");
        var type = Load(package, "HerbalMedicinals.dll").GetType("HerbalMedicinals.MedicinalsMod", true)!;
        var system = (ModSystem)Activator.CreateInstance(type)!;
        var field = type.GetField("Config")!;
        using var file = package.GetEntry("assets/herbalmedicinals/config/medicinals.json")!.Open();
        var config = JsonSerializer.Deserialize(file, field.FieldType, new JsonSerializerOptions {
            IncludeFields = true, PropertyNameCaseInsensitive = true })!;
        field.SetValue(system, config);
        var doses = (IDictionary)config.GetType().GetField("Doses")!.GetValue(config)!;
        var loader = (IModLoader)RoutingProxy.Make(typeof(IModLoader), (_, args) =>
            (string)args![0]! == type.FullName ? system : null);
        var logger = (ILogger)RoutingProxy.Make(typeof(ILogger), (_, _) => null);
        var api = (ICoreServerAPI)RoutingProxy.Make(typeof(ICoreServerAPI), (m, _) => m.Name == "get_ModLoader" ? loader : logger);
        var bridge = HerbalMedicinalsCompatibility.Connect(api) ?? throw new Exception("Medicinals binding failed");
        var patient = new Patient { Alive = true };
        var player = FixturePlayer.Make(patient, null!);
        patient.World = (IServerWorldAccessor)RoutingProxy.Make(typeof(IServerWorldAccessor), (m, _) =>
            m.Name == "get_Side" ? EnumAppSide.Server : m.Name == "PlayerByUid" ? player : null);
        typeof(Entity).GetProperty("Properties")!.SetValue(patient, new EntityProperties { Server = new EntityServerProperties([], new()) });
        var tick = type.GetMethod("Tick", [typeof(EntityAgent), typeof(double)])!;
        void Advance(double at) => tick.Invoke(system, [patient, at]);
        float Dose(string key, double at) => (float)type.GetMethod("Take")!.Invoke(system, [patient, key, doses[key], at])!;
        void Clear() => type.GetMethod("Clear")!.Invoke(system, [patient]);
        Require(bridge.Status(player) is null && bridge.Relief(patient) == 0, "Unmedicated player got a status.");
        Dose("laudanum", 1);
        var frame = FrameworkState.Create("med-test") with { MuscleSoreness = 1, ExternalPainRelief = bridge.Relief(patient) };
        Require(Math.Abs(Treatments.Pain(frame) - .35 * .7) < 1e-6
            && Treatments.Pain(frame with { TreatmentEffectsEnabled = false }) == .35
            && !JsonSerializer.Serialize(frame).Contains("ExternalPainRelief"), "Relief was skipped, stacked or persisted.");
        var status = bridge.Status(player)!;
        Require(status.Icon.Detail.Contains("持续治疗") && status.Icon.Detail.Contains("镇痛 30%")
            && status.Icon.Detail.Contains("耐受减效") && status.Icon.Detail.Contains("依赖"), status.Icon.Detail);
        Require(status.Conditions.Length == 2 && status.Conditions.All(r => r.Available && r.Detail.StartsWith("来源：罂粟类"))
            && status.Conditions[0].Text.Contains("依赖积累 16%") && status.Conditions[0].Detail.Contains("负荷清零")
            && status.Conditions[1].Detail.Contains("15.3%"), "Dependence buildup or tolerance missing.");
        Advance(2.5);
        for (var i = 0; i < 10; i++) { bridge.Status(player); bridge.Relief(patient); }
        Advance(4);
        Require(Math.Abs(patient.Healing - 4) < 1e-5 && bridge.Relief(patient) == 0 && patient.Poison == 0,
            "Reading status duplicated or suppressed scheduled healing.");
        Require(Dose("laudanum", 4) < 1, "Native tolerance was lost.");
        Clear();
        for (var i = 0; i < 8; i++) Dose("laudanum", 10);
        Require(bridge.Status(player)?.Icon.Key == "med-poison", "Overdose did not reach the HUD.");
        var overdose = bridge.Status(player)!.Conditions;
        Require(overdose[0].Key == "syndrome-med-poison-opiate" && overdose[0].Detail.Contains("负荷 320%")
            && overdose[0].Detail.Contains("13.2 HP/h") && overdose[1].Text.Contains("依赖 128%"),
            "Overdose load, rate or above-threshold dependence missing.");
        Advance(10.25);
        var poison = patient.Poison;
        Require(poison > 0 && bridge.Status(player)?.Icon.Key == "med-poison" && patient.Poison == poison,
            "Poisoning was lost or charged again during projection.");
        Dose("charcoaldraught", 10.25);
        Dose("charcoaldraught", 10.25);
        Require(bridge.Status(player)?.Icon.Key != "med-poison", "Purging left a stale overdose warning.");
        Advance(23);
        Require(bridge.Status(player)?.Icon.Key == "med-withdrawal" && bridge.Relief(patient) < 0
            && Treatments.Pain(new() { ExternalPainRelief = bridge.Relief(patient) }) > 0, "Withdrawal ache missing.");
        var withdrawal = bridge.Status(player)!.Conditions[0];
        Require(withdrawal.Key == "syndrome-med-withdrawal-opiate" && withdrawal.Detail.Contains("13 h")
            && withdrawal.Detail.Contains("移速 -10%") && withdrawal.Detail.Contains("饥饿速率 +25%")
            && withdrawal.Detail.Contains("治疗效率 -20%") && withdrawal.Detail.Contains("戒断疼痛 +15%"), withdrawal.Detail);
        Dose("valeriantea", 23);
        var eased = bridge.Status(player)!.Conditions[0];
        Require(eased.Detail.Contains("戒断缓解 30%") && eased.Detail.Contains("移速 -7%")
            && eased.Detail.Contains("戒断疼痛 +10.5%"), eased.Detail);
        Dose("weaningtonic", 23);
        var suppressed = bridge.Status(player)!.Conditions;
        Require(suppressed[0].Detail.Contains("戒断缓解 100%") && !suppressed[0].Detail.Contains("移速")
            && suppressed[1].Detail.Contains("每天减少 0.9"), "Suppressed penalties or accelerated recovery incorrect.");
        Dose("digitalis", 23);
        Dose("digitalis", 23);
        player.LanguageCode = "en";
        var mixed = bridge.Status(player)!;
        Require(mixed.Icon.Key == "med-poison" && mixed.Conditions[0].Detail.Contains("Source: Foxglove")
            && mixed.Conditions[0].Detail.Contains("2.4 HP/h") && mixed.Conditions[1].Detail.Contains("Source: Opiates")
            && mixed.Conditions.All(r => r.Key.StartsWith("syndrome-med-") && r.Detail.StartsWith("Source: "))
            && mixed.Conditions.Select(r => r.Key).Distinct().Count() == mixed.Conditions.Length,
            "Concurrent drug families lost source, priority or localization.");
        Advance(200);
        Require(bridge.Status(player) is null, "Recovered drug conditions stayed in the panel.");
        Clear();
        Require(bridge.Status(player) is null && bridge.Relief(patient) == 0, "Cleared medication still active.");
        player.LanguageCode = "zh-cn";
        foreach (var code in new[] { "laudanum", "hempextract", "henbanedraught", "cocaextract", "meadowsweetessence",
            "absinthe", "valeriantea", "digitalis", "ephedratea", "betelquid" })
            for (var i = 0; i < 10; i++) Dose(code, 201);
        var all = bridge.Status(player)!.Conditions;
        Require(all.Count(r => r.Key.StartsWith("syndrome-med-poison-")) == 8
            && all.Count(r => r.Key.StartsWith("syndrome-med-habit-")) == 6
            && all.Count(r => r.Key.StartsWith("syndrome-med-tolerance-")) == 7
            && all.All(r => r.Detail.StartsWith("来源：") && !r.Detail.Contains("其他药物")),
            "Unexpected overdose, dependence or tolerance in the ten drug families.");
        SnapshotChecks.Run((bridge, patient));
        Console.WriteLine("PASS Herbal Medicinals ten families, mixed doses, tolerance, withdrawal relief, overdose, purging and single native healing");
    }
}
