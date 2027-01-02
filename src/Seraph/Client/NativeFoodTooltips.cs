using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace Seraph.Client;

/// <summary>Remove only verified vanilla satiety/category projections; preserve health and other mod text.</summary>
internal sealed class NativeFoodTooltips : IDisposable
{
    private readonly Harmony harmony = new("vsslssmod.foodtooltips");
    internal NativeFoodTooltips()
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldItemInfo)),
            postfix: new HarmonyMethod(typeof(NativeFoodTooltips), nameof(StripBase)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockPie), nameof(BlockPie.GetHeldItemInfo)),
            postfix: new HarmonyMethod(typeof(NativeFoodTooltips), nameof(PieInfo)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockMeal), nameof(BlockMeal.GetContentNutritionFacts),
            [typeof(IWorldAccessor), typeof(ItemSlot), typeof(ItemStack[]), typeof(EntityAgent), typeof(bool), typeof(float), typeof(float)]),
            postfix: new HarmonyMethod(typeof(NativeFoodTooltips), nameof(StripMeal)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CollectibleBehaviorHealingItem), nameof(CollectibleBehaviorHealingItem.GetHeldItemInfo)),
            postfix: new HarmonyMethod(typeof(NativeFoodTooltips), nameof(BandageInfo)));
    }
    private sealed class LocaleCache(string? locale, ITranslationService? service, Regex[] basePatterns,
        HashSet<string> categories, string nutritionFactsHeader, Regex[] mealSatietyPatterns)
    {
        internal readonly string? Locale = locale;
        internal readonly ITranslationService? Service = service;
        internal readonly Regex[] BasePatterns = basePatterns;
        internal readonly HashSet<string> Categories = categories;
        internal readonly string NutritionFactsHeader = nutritionFactsHeader;
        internal readonly Regex[] MealSatietyPatterns = mealSatietyPatterns;
    }

    private static LocaleCache? localeCache;

    private static bool Ready(IWorldAccessor world) => world.Side == EnumAppSide.Client
        && world.Api.ModLoader.GetModSystem<SeraphModSystem>().ClientBridge?.Foods is not null;
    private static void PieInfo(BlockPie __instance, ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        // BlockPie builds its own description without invoking collectible behaviors.
        var behaviors = __instance.CollectibleBehaviors;
        if (behaviors is null) return;
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            if (behaviors[i] is FoodInfoBehavior behavior)
            {
                behavior.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
                return;
            }
        }
    }
    private static void BandageInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world)
    {
        if (!TooltipText.IsMainThread || world.Side != EnumAppSide.Client || inSlot.Itemstack?.Collectible.Code is not { Domain: "game" } code
            || code.Path is not ("bandage-clean" or "bandage-alcoholed")) return;
        var bridge = world.Api.ModLoader.GetModSystem<SeraphModSystem>().ClientBridge;
        if (bridge is { HasFreshSnapshot: true, Snapshot.OwnWoundCare: true })
            TooltipText.AppendItem(dsc, Lang.Get("vsslssmod:medical-bandage-item"));
    }
    private static string Pattern(string key, params object[] args) => "^" + Regex.Escape(Lang.Get(key, args))
        .Replace("\\{0}", "(?<first>[-+0-9.,]+)").Replace("\\{1}", "(?<hp>[-+0-9.,]+)") + "$";
    private static LocaleCache GetLocaleCache()
    {
        var locale = Lang.CurrentLocale;
        ITranslationService? service = null;
        if (locale is not null) Lang.AvailableLanguages.TryGetValue(locale, out service);
        var cached = localeCache;
        if (cached is not null && cached.Locale == locale && ReferenceEquals(cached.Service, service))
            return cached;
        var categories = new HashSet<string>(StringComparer.Ordinal);
        var foodCategories = Enum.GetValues<EnumFoodCategory>();
        var mealPatterns = new Regex[foodCategories.Length];
        for (var i = 0; i < foodCategories.Length; i++)
        {
            var name = Lang.Get("foodcategory-" + foodCategories[i].ToString().ToLowerInvariant());
            categories.Add(Lang.Get("Food Category: {0}", name));
            mealPatterns[i] = new Regex(
                Pattern("nutrition-facts-line-satiety", name, "{1}").Replace("(?<hp>[-+0-9.,]+)", "[-+0-9.,]+"),
                RegexOptions.Compiled);
        }
        Regex[] basePatterns = [
            new(Pattern("When eaten: {0} sat", "{0}"), RegexOptions.Compiled),
            new(Pattern("liquid-when-drunk-saturation", "{0}"), RegexOptions.Compiled),
            new(Pattern("When eaten: {0} sat, {1} hp", "{0}", "{1}"), RegexOptions.Compiled),
            new(Pattern("liquid-when-drunk-saturation-hp", "{0}", "{1}"), RegexOptions.Compiled)
        ];
        cached = new LocaleCache(locale, service, basePatterns, categories, Lang.Get("Nutrition Facts"), mealPatterns);
        localeCache = cached;
        return cached;
    }
    private static ReadOnlySpan<char> TrimTrailingCarriageReturn(ReadOnlySpan<char> line)
    {
        while (line.Length > 0 && line[^1] == '\r') line = line[..^1];
        return line;
    }
    private static void AppendWithoutCarriageReturn(StringBuilder target, ReadOnlySpan<char> text)
    {
        var cr = text.IndexOf('\r');
        if (cr < 0) { target.Append(text); return; }
        while (cr >= 0)
        {
            target.Append(text[..cr]);
            text = text[(cr + 1)..];
            cr = text.IndexOf('\r');
        }
        target.Append(text);
    }
    private static void StripBase(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world)
    {
        if (!TooltipText.IsMainThread || !Ready(world) || inSlot.Itemstack is null || dsc.Length == 0) return;
        var cache = GetLocaleCache();
        var categories = cache.Categories.GetAlternateLookup<ReadOnlySpan<char>>();
        var patterns = cache.BasePatterns;
        var text = dsc.ToString();
        StringBuilder? rebuilt = null;
        var hasOutput = false;
        var start = 0;
        while (true)
        {
            var nl = text.IndexOf('\n', start);
            var end = nl < 0 ? text.Length : nl;
            var line = TrimTrailingCarriageReturn(text.AsSpan(start, end - start));
            string? cleanedLine = null;
            if (line.IndexOf('\r') >= 0)
            {
                cleanedLine = line.ToString().Replace("\r", "");
                line = cleanedLine.AsSpan();
            }

            var stripped = categories.Contains(line);
            string? replacement = null;
            if (!stripped)
            {
                for (var i = 0; i < patterns.Length; i++)
                {
                    if (!patterns[i].IsMatch(line)) continue;
                    stripped = true;
                    var match = patterns[i].Match(cleanedLine ?? line.ToString());
                    if (match.Groups["hp"].Success)
                        replacement = Lang.Get("vsslssmod:food-native-health", match.Groups["hp"].Value);
                    break;
                }
            }

            if (stripped)
            {
                if (rebuilt is null)
                {
                    rebuilt = new StringBuilder(text.Length);
                    if (start > 0)
                    {
                        AppendWithoutCarriageReturn(rebuilt, text.AsSpan(0, start - 1));
                        hasOutput = true;
                    }
                }
                if (replacement is not null)
                {
                    if (hasOutput) rebuilt.Append('\n');
                    rebuilt.Append(replacement);
                    hasOutput = true;
                }
            }
            else if (rebuilt is not null)
            {
                if (hasOutput) rebuilt.Append('\n');
                rebuilt.Append(line);
                hasOutput = true;
            }

            if (nl < 0) break;
            start = nl + 1;
        }
        if (rebuilt is not null) dsc.Clear().Append(rebuilt);
    }
    private static void StripMeal(IWorldAccessor world, ref string __result)
    {
        if (!TooltipText.IsMainThread || !Ready(world) || string.IsNullOrEmpty(__result)) return;
        // The verified method returns only a header, category satiety lines and an optional final health line.
        var cache = GetLocaleCache();
        var header = cache.NutritionFactsHeader.AsSpan();
        var patterns = cache.MealSatietyPatterns;
        var text = __result;
        StringBuilder? kept = null;
        var start = 0;
        while (true)
        {
            var nl = text.IndexOf('\n', start);
            var end = nl < 0 ? text.Length : nl;
            var line = TrimTrailingCarriageReturn(text.AsSpan(start, end - start));
            if (line.IndexOf('\r') >= 0) line = line.ToString().Replace("\r", "").AsSpan();

            var strip = line.Equals(header, StringComparison.Ordinal);
            if (!strip)
            {
                for (var i = 0; i < patterns.Length; i++)
                {
                    if (patterns[i].IsMatch(line)) { strip = true; break; }
                }
            }

            if (!strip)
            {
                if (kept is not null)
                    kept.Append('\n').Append(line);
                else if (!line.IsWhiteSpace())
                {
                    kept = new StringBuilder(text.Length - start);
                    kept.Append(line);
                }
            }

            if (nl < 0) break;
            start = nl + 1;
        }
        if (kept is null) { __result = ""; return; }
        var trimmed = kept.ToString().Trim();
        __result = trimmed.Length > 0 ? trimmed + "\n" : "";
    }
    public void Dispose() => harmony.UnpatchAll("vsslssmod.foodtooltips");
}
