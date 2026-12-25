using System.Reflection;
using System.Text.Json;
using Seraph.Client;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Icon = (string Id, string Texture, string Tooltip, bool Border, bool Sparkles);

internal static class StatusHudChecks
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static void Run()
    {
        var locale = Lang.CurrentLocale;
        var savedEnglish = Lang.AvailableLanguages.GetValueOrDefault("en");
        var translation = new TranslationService("en", null!, null!, EnumLinebreakBehavior.AfterWord);
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText("assets/vsslssmod/lang/en.json"))!;
        typeof(TranslationService).GetField("entryCache", All)!.SetValue(translation, entries.ToDictionary(p => "vsslssmod:" + p.Key, p => p.Value));
        typeof(TranslationService).GetField("loaded", All)!.SetValue(translation, true);
        Lang.AvailableLanguages["en"] = translation; Lang.ChangeLanguage("en");
        try
        {
            var cache = new Dictionary<string, object>();
            var api = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, _) =>
                m.Name == "get_ObjectCache" ? cache : throw new Exception(m.Name));
            var provider = new StatusIconPublisher(api);
            var snapshot = new ServerSnapshot { StatusIcons = [
                new() { Key = "heat-illness", Available = true, Active = true, Detail = "Duplicated clinical description" },
                new() { Key = "sleep", Available = true },
                new() { Key = "defecation", Active = true },
                new() { Key = "bug", Available = true, Active = true, Detail = "Attached for 3 hours" },
                new() { Key = "scent", Available = true, Active = true, Detail = "Raw meat bait is near" },
                new() { Key = "smoke", Available = true, Active = true },
                new() { Key = "chemical-gas", Available = true, Active = true }
            ] };
            provider.Update(snapshot, 2); // Optional HUD absent.
            provider.Update(null, 0);
            Icon[] icons = [];
            var calls = 0;
            cache["seraphstatushud:publish-v1"] = (Action<string, Icon[]>)((source, items) =>
            {
                Require(source == "vsslssmod", "Incorrect HUD source");
                icons = items;
                calls++;
            });
            provider.Update(snapshot, 0);
            Require(icons.Length == 5 && icons[0].Id == "scent" && icons[1].Id == "smoke"
                && icons[2].Id == "chemical-gas" && icons[3].Id == "bug" && icons[4].Id == "heat-illness",
                "Environmental warnings, inactive icons or incorrect ordering are incorrect");
            Require(icons[3].Tooltip.Contains("Attached for 3 hours") && !icons[3].Tooltip.Contains("Active"), "Bug hover lost live detail");
            Require(!icons[4].Tooltip.Contains("Duplicated") && icons[4].Tooltip.Contains("cool down"), "Heat advice missing");
            Require(icons[4].Texture == "seraphstatushud:textures/gui/status/ch4ver/hot.png" && icons.All(icon => !icon.Border), "Unexpected status texture or red frame");
            Require(icons[0].Tooltip.Contains("Nearby wolves") && icons[0].Tooltip.Contains("Raw meat bait is near")
                && icons[1].Tooltip.Contains("smoke plume")
                && icons[2].Tooltip.Contains("chemical gas"), "Environmental warning details are missing.");
            for (var i = 0; i < 100; i++) provider.Update(snapshot, 0);
            Require(calls == 1, "Unchanged frames republish icons");
            provider.Update(snapshot, 1);
            Require(icons.Length == 6 && !icons[5].Border && !icons[5].Sparkles && icons[5].Texture.EndsWith("dark-adaptation-close.png"), "Closed eye lost");
            provider.Update(snapshot, 2);
            Require(icons[5].Sparkles && icons[5].Texture.EndsWith("dark-adaptation-open.png"), "Open eye lost");
            snapshot.IsClosedEyeResting = true;
            provider.Update(snapshot, 2);
            Require(icons.Length == 5, "Resting retains eye");
            provider.Update(new ServerSnapshot { StatusIcons = [
                new() { Key = "dysentery", Available = true, Active = true, Detail = "Source: Shigella (pond water)" }] }, 0);
            Require(icons.Single().Tooltip.Contains("Source: Shigella (pond water)"), "Dysentery hover lost the infection source");
            provider.Update(new ServerSnapshot { StatusIcons = [
                new() { Key = "med-poison", Available = true, Active = true, Detail = "Opiates · Load 120%" }] }, 0);
            Require(icons.Single().Tooltip.Contains("Overdose") && icons.Single().Tooltip.Contains("120%")
                && icons.Single().Border && icons.Single().Texture.EndsWith("badge-warning.png"), "Overdose HUD warning missing.");
            provider.Update(new ServerSnapshot { TeaPressureOffset = .075 }, 0);
            Require(icons.Length == 1 && icons[0].Id == "tea-alert" && !icons[0].Border
                && icons[0].Texture == "seraphstatushud:textures/gui/status/herbalinfusions/tea-alert.png"
                && icons[0].Tooltip.Contains("Tea alertness"), "Tea icon missing");
            provider.Update(new ServerSnapshot { TeaPressureOffset = 0 }, 0);
            Require(icons.Length == 0, "Expired tea retained");
            provider.Update(new ServerSnapshot { TeaPressureOffset = .1, IsSleeping = true }, 0);
            Require(icons.Length == 0, "Sleeping retains tea");
            provider.Update(snapshot, 0);
            provider.Update(null, 2);
            Require(icons.Length == 0, "Expired snapshot retains icons");
            provider.Update(new ServerSnapshot { IsSleeping = true }, 2);
            Require(icons.Length == 0, "Sleeping retains eye");
            Console.WriteLine("PASS optional status HUD integration, ordering, hover details, dark stages, expiry and frame reuse");
        }
        finally
        {
            if (savedEnglish is not null) Lang.AvailableLanguages["en"] = savedEnglish;
            else Lang.AvailableLanguages.Remove("en");
            Lang.ChangeLanguage(locale);
        }
    }
}
