using System.Collections;
using Seraph.Network;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

/// <summary>
/// Medicinals owns doses, tolerance, habit, damage modifiers and the game-hour clock.
/// Its Heal and Poison events already reach ChangeOwnHealth via NativePhysiologyBridge.
/// Never call Take, Tick or Report here (even Report advances the external simulation).
/// </summary>
internal sealed class HerbalMedicinalsCompatibility
{
    private readonly Func<Entity, float> relief;
    internal sealed record Projection(StatusIconSnapshot Icon, PanelMetric[] Conditions);
    private sealed record Family(float Limit, float PoisonPerHour, float WantAt, float WantAfterHours,
        float HabitLostPerDay, float WantAche, Dictionary<string, float> Penalties);
    private readonly Dictionary<string, Family> families = [];
    private readonly Dictionary<string, (float HealingPerHour, float Ease, float Fade)> medicines = [];
    private readonly float sleepMends;
    private readonly bool withdrawalEnabled;
    private readonly float toleranceWeakens;

    internal static HerbalMedicinalsCompatibility? Connect(ICoreServerAPI api)
    {
        try
        {
            var system = api.ModLoader.GetModSystem("HerbalMedicinals.MedicinalsMod")
                ?? throw new InvalidOperationException("MedicinalsMod not loaded.");
            var bridge = new HerbalMedicinalsCompatibility(system);
            api.Logger.Notification("[vsslssmod] Herbal Medicinals pain and medical status enabled.");
            return bridge;
        }
        catch (Exception ex)
        {
            api.Logger.Warning("[vsslssmod] Herbal Medicinals status unavailable: {0}", ex.GetBaseException().Message);
            return null;
        }
    }

    private HerbalMedicinalsCompatibility(object system)
    {
        // Bind once after assets and server overrides have loaded.
        static T Read<T>(object obj, string field) => obj.GetType().GetField(field)?.GetValue(obj) is T value
            ? value : throw new MissingFieldException(obj.GetType().FullName, field);
        var method = system.GetType().GetMethod("ReliefOf", [typeof(Entity)])
            ?? throw new MissingMethodException("MedicinalsMod.ReliefOf");
        relief = method.CreateDelegate<Func<Entity, float>>(system);
        var config = Read<object>(system, "Config");
        toleranceWeakens = Read<float>(config, "ToleranceWeakens");
        sleepMends = Math.Max(1, Read<float>(config, "SleepMends"));
        withdrawalEnabled = Read<bool>(Read<object>(config, "Settings"), "Wants");
        foreach (DictionaryEntry entry in Read<IDictionary>(config, "Families"))
        {
            var family = entry.Value!;
            families[(string)entry.Key] = new(Read<float>(family, "Limit"), Read<float>(family, "PoisonPerHour"),
                Read<float>(family, "WantAt"), Read<float>(family, "WantAfterHours"),
                Read<float>(family, "HabitLostPerDay"), Read<float>(family, "WantAche"),
                Read<Dictionary<string, float>>(family, "Want"));
        }
        foreach (DictionaryEntry entry in Read<IDictionary>(config, "Doses"))
        {
            var hours = Read<float>(entry.Value!, "Hours");
            var heal = Read<float>(entry.Value!, "Heal");
            medicines[(string)entry.Key] = (hours > 0 && heal > 0 ? heal / hours : 0,
                Read<float>(entry.Value!, "WantEase"), Read<float>(entry.Value!, "HabitFade"));
        }
    }

    internal double Relief(Entity entity)
    {
        if (entity.Attributes.GetTreeAttribute("herbalmedicinals") is null) return 0;
        var value = relief(entity);
        return float.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
    }

    internal Projection? Status(IServerPlayer player)
    {
        var entity = player.Entity;
        if (entity.Attributes.GetTreeAttribute("herbalmedicinals") is not { } state) return null;
        string Text(string key, params object[] args) => LocalizedText.GetL(player.LanguageCode, "vsslssmod:med-" + key, args);
        var lines = new List<string>();
        var net = Relief(entity);
        if (net != 0) lines.Add(Text(net > 0 ? "relief" : "ache", Math.Abs(net) * 100));
        var healing = 0d;
        var hours = 0d;
        var ease = 0f;
        var fade = 1f;
        var last = state.GetDouble("last");
        if (state.GetTreeAttribute("doses") is { } doses)
            foreach (var entry in doses)
            {
                if (doses.GetTreeAttribute(entry.Key) is not { } dose || dose.GetDouble("until") <= last) continue;
                hours = Math.Max(hours, dose.GetDouble("until") - last);
                if (!medicines.TryGetValue(entry.Key, out var medicine)) continue;
                healing += medicine.HealingPerHour * dose.GetFloat("strength");
                ease = Math.Max(ease, Math.Min(1, medicine.Ease));
                fade = Math.Max(fade, medicine.Fade);
            }
        if (hours > 0) lines.Add(Text("duration", hours));
        if (healing > 0) lines.Add(Text("healing", healing));
        // Conditions are read-only panel rows. They never enter the infection
        // ledger, affect immunity or extend an expired external effect.
        var conditions = new List<(int Priority, PanelMetric Row)>();
        var icon = "med-active";
        if (state.GetTreeAttribute("fam") is { } familyState)
            foreach (var (key, limits) in families)
            {
                if (familyState.GetTreeAttribute(key) is not { } family) continue;
                var load = family.GetFloat("load");
                var tolerance = family.GetFloat("tol");
                var habit = family.GetFloat("habit");
                var poison = family.GetBool("poisoned");
                var want = family.GetBool("wanting");
                if (!poison && !want && Math.Max(load, Math.Max(tolerance, habit)) <= .005f) continue;
                var name = key is "opiate" or "hemp" or "nightshade" or "coca" or "salicin" or "absinthe"
                    or "valerian" or "foxglove" or "ephedra" or "betel" ? Text("family-" + key) : Text("other");
                var details = new List<string> { name };
                var source = LocalizedText.GetL(player.LanguageCode, "vsslssmod:disease-source", name);
                void Add(int priority, string condition, string label, string detail) =>
                    conditions.Add((priority, new PanelMetric {
                        Available = true, Key = "syndrome-med-" + condition + "-" + key,
                        Text = name + " · " + label, Detail = source + "\n" + detail
                    }));

                var loadPercent = limits.Limit > 0 ? load * 100 / limits.Limit : 0;
                if (poison)
                {
                    icon = "med-poison";
                    details.Add(Text("poison"));
                    var rate = Math.Max(0, load - limits.Limit) * limits.PoisonPerHour;
                    Add(0, "poison", Text("poison"), Text("load", loadPercent) + "\n"
                        + Text("poison-rate", rate) + "\n" + Text("poison-help"));
                }
                if (want)
                {
                    if (icon != "med-poison") icon = "med-withdrawal";
                    details.Add(Text("withdrawal"));
                    var symptoms = new List<string> { Text("since", Math.Max(0, last - family.GetDouble("last"))) };
                    if (ease > 0) symptoms.Add(Text("ease", ease * 100));
                    if (ease < 1)
                    {
                        if (limits.WantAche > 0) symptoms.Add(Text("ache", limits.WantAche * (1 - ease) * 100));
                        foreach (var (stat, value) in limits.Penalties)
                            if (stat is "walkspeed" or "hungerrate" or "healingeffectivness" or "miningSpeedMul" or "rangedWeaponsAcc")
                                symptoms.Add(Text("penalty-" + stat.ToLowerInvariant(), value * (1 - ease) * 100));
                    }
                    Add(1, "withdrawal", Text("withdrawal-title"), string.Join("\n", symptoms));
                }
                if (load > 0 && limits.Limit > 0) details.Add(Text("load", loadPercent));
                if (tolerance > .005f && toleranceWeakens > 0)
                {
                    var reduction = 100 - 100 / (1 + tolerance * toleranceWeakens);
                    var label = Text("tolerance", reduction);
                    details.Add(label);
                    Add(3, "tolerance", label, Text("next-dose", reduction));
                }
                if (habit > .005f && limits.WantAt > 0)
                {
                    // Preserve progress above the threshold so a falling habit is visible.
                    var percent = habit * 100 / limits.WantAt;
                    var label = Text(habit < limits.WantAt ? "habit-building" : "habit", percent);
                    details.Add(label);
                    var decay = limits.HabitLostPerDay * fade;
                    if (entity.GetBehavior<EntityBehaviorTiredness>()?.IsSleeping == true) decay *= sleepMends;
                    var progress = Text("habit-progress", habit, limits.WantAt) + "\n"
                        + (load > 0 ? Text("habit-paused") : Text("habit-decay", decay));
                    if (withdrawalEnabled) progress += "\n" + Text("threshold", limits.WantAfterHours);
                    Add(2, "habit", label, progress);
                }
                lines.Add(string.Join(" · ", details));
            }
        if (lines.Count == 0) return null;
        return new(new() { Key = icon, Available = true, Active = true, Detail = string.Join("\n", lines) },
            conditions.OrderBy(c => c.Priority).Select(c => c.Row).ToArray());
    }
}
