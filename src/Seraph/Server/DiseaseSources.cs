using Seraph.Core.Framework;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    // Keep language-independent keys in the save. Resolve names in the viewer's
    // language, even if they changed it after eating or drinking.
    private static string? ExposureName(IServerPlayer player, string key)
    {
        string? Read(string locale)
        {
            if (!Lang.AvailableLanguages.TryGetValue(locale, out var service)) return null;
            // Some collectible names require stack-specific arguments. Never format
            // those templates without the original stack.
            var name = service.GetUnformatted(key);
            if (name == key) name = service.GetMatchingIfExists(key);
            return !string.IsNullOrWhiteSpace(name) && name != key && name.IndexOfAny(['{', '<', '\n']) < 0
                ? name : null;
        }
        return Read(player.LanguageCode ?? Lang.CurrentLocale) ?? Read("en");
    }

    private static string ExposureDescription(IServerPlayer player, string pathogen, string source)
    {
        if (source.StartsWith("water/", StringComparison.Ordinal))
        {
            var water = ExposureName(player, "vsslssmod:water-source-" + source[6..]);
            return water is null ? L(player, "disease-source-water") : L(player, "disease-source-drink", water);
        }
        if (source.StartsWith("food/", StringComparison.Ordinal) || source.StartsWith("spoiled/", StringComparison.Ordinal))
        {
            var split = source.IndexOf('/');
            var food = ExposureName(player, source[(split + 1)..]) ?? L(player, "disease-food-generic");
            return L(player, "disease-source-" + source[..split], food);
        }
        var key = source switch
        {
            "food" => "ingested-food",
            "spoiled" => "spoiled-food",
            "verified-ingestion" => "ingestion",
            "contaminated-wound" or "animal-bite" or "insect-bite" or "washing-water-contact"
                or "nearby-respiratory-carrier" or "barrier-capacity-loss" => source,
            _ when source == "environment-" + pathogen => Pathogens.Airborne(pathogen) ? "air" : "skin",
            _ when source.Contains(':') => "addon",
            _ => "unknown"
        };
        return L(player, "disease-source-" + key);
    }

    private static string SyndromeSource(Session s, FrameworkState frame, string id)
    {
        string Cause(string pathogen, string source) => L(s.Player, "disease-source-cause",
            L(s.Player, "effect-" + pathogen), ExposureDescription(s.Player, pathogen, source));

        var kit = id switch
        {
            "food-poisoning" => SymptomKit.FoodPoisoning,
            "dysentery" => SymptomKit.Dysentery,
            "fever" => SymptomKit.Fever,
            _ => SymptomKit.None
        };
        if (kit != SymptomKit.None)
            return string.Join("\n", frame.Diseases.Where(d => DiseaseSyndromes.Kit(d.Pathogen) == kit
                && Treatments.Burden(frame, d) > 0).Select(d => Cause(d.Pathogen, d.Source)));
        if (id == "sepsis" && frame.Syndromes.SepsisOrigin is { } origin)
            return Cause(origin.Pathogen, origin.Source);
        return L(s.Player, "disease-source", L(s.Player, "disease-source-" + id));
    }
}
