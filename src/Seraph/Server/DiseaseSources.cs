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
            "unattributed-exposure" => "unattributed-exposure",
            "multiple-exposures" => "multiple-exposures",
            "food" => "ingested-food",
            "spoiled" => "spoiled-food",
            "verified-ingestion" => "ingestion",
            "barrier-capacity-loss-ingestion" => "barrier-ingestion",
            "barrier-capacity-loss-airborne" => "barrier-airborne",
            "barrier-capacity-loss-skin" => "barrier-skin",
            "contaminated-wound" or "animal-bite" or "insect-bite" or "washing-water-contact"
                or "nearby-respiratory-carrier" or "barrier-capacity-loss" => source,
            _ when source == "environment-" + pathogen => Pathogens.Airborne(pathogen) ? "air" : "skin",
            _ when source.Contains(':') => "addon",
            _ => "unknown"
        };
        return L(player, "disease-source-" + key);
    }

    private static string ExposureSummary(IServerPlayer player, DiseaseState disease)
    {
        if (disease.SourceHazards.Count == 0) return ExposureDescription(player, disease.Pathogen, disease.Source);
        var sources = disease.SourceHazards.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).ToArray();
        var records = sources.Take(3).Select(p => ExposureDescription(player, disease.Pathogen, p.Key)).ToArray();
        return string.Join("；", records) + (sources.Length > records.Length
            ? L(player, "disease-source-additional", sources.Length - records.Length) : "");
    }

    private static string SyndromeSource(Session s, FrameworkState frame, string id)
    {
        string Cause(string pathogen, string exposure) => L(s.Player, "disease-source-cause",
            L(s.Player, "effect-" + pathogen), exposure);

        var kit = id switch
        {
            "food-poisoning" => SymptomKit.FoodPoisoning,
            "dysentery" => SymptomKit.Dysentery,
            "fever" => SymptomKit.Fever,
            _ => SymptomKit.None
        };
        if (kit != SymptomKit.None)
            return string.Join("\n", frame.Diseases.Where(d => DiseaseSyndromes.Kit(d.Pathogen) == kit
                && Treatments.Burden(frame, d) > 0).Select(d => Cause(d.Pathogen, ExposureSummary(s.Player, d))));
        if (id == "sepsis" && frame.Syndromes.SepsisOrigin is { } origin)
            return Cause(origin.Pathogen, ExposureDescription(s.Player, origin.Pathogen, origin.Source));
        return L(s.Player, "disease-source", L(s.Player, "disease-source-" + id));
    }
}
