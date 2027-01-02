using System.Reflection;
using System.Text.Json;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using Path = System.IO.Path;

internal static class HandbookChecks
{
    internal static void Run(string? nativeGame, bool configureCairo = false)
    {
        if (!OperatingSystem.IsWindows() || nativeGame is null)
            throw new Exception("Handbook Cairo verification requires the Windows game directory.");
        if (configureCairo) System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Context).Assembly, (name, _, _) =>
            System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(nativeGame, "Lib", name == "nanosvg" ? "nanosvg.dll" : "libcairo-2.dll")));
        var paths = Directory.GetFiles("assets/vsslssmod/config/handbook", "*.json").Order().ToArray();
        var originalScale = RuntimeEnv.GUIScale;
        var originalLocale = Lang.CurrentLocale;
        var saved = new[] { "en", "zh-cn" }.ToDictionary(k => k,
            k => Lang.AvailableLanguages.TryGetValue(k, out var service) ? service : null);
        var logger = RoutingProxy.Make(typeof(ILogger), (_, _) => null);
        Context? previewContext = null;
        LinkTextComponent? composingLink = null;
        var uploads = 0;
        var gui = RoutingProxy.Make(typeof(IGuiAPI), (m, args) => {
            if (m.Name != "LoadOrUpdateCairoTexture") throw new Exception("Unexpected handbook GUI operation: " + m.Name);
            // Native links compose their own textures. Capture the normal texture
            // onto the preview without creating an OpenGL context.
            if (previewContext is not null && composingLink is not null && uploads++ == 0)
            {
                previewContext.SetSourceSurface((ImageSurface)args![0]!,
                    (int)composingLink.BoundsPerLine.Min(b => b.X), (int)composingLink.BoundsPerLine.Min(b => b.Y));
                previewContext.Paint();
            }
            return null;
        });
        // VTML resolves itemstack tags while laying out the page. Test-Handbook.ps1 checks the asset codes.
        var world = RoutingProxy.Make(typeof(IClientWorldAccessor), (m, args) => m.Name switch {
            "GetBlock" => new Block { Code = (AssetLocation)args![0]!, BlockId = 1 },
            "GetItem" => new Item { Code = (AssetLocation)args![0]!, ItemId = 1 },
            _ => throw new Exception(m.Name)
        });
        var registry = RoutingProxy.Make(typeof(IClassRegistryAPI), (_, _) => null);
        var client = (ICoreClientAPI)RoutingProxy.Make(typeof(ICoreClientAPI), (m, _) => m.Name switch {
            "get_Logger" => logger, "get_Gui" => gui, "get_World" => world,
            "get_ClassRegistry" => registry, _ => throw new Exception(m.Name)
        });
        var layouts = 0;
        var previews = 0;
        var output = TestArtifacts.DirectoryPath("handbook-render");
        try
        {
            foreach (var locale in saved.Keys)
            {
                // Match assets/game/lang/languages.json, including Chinese's native character wrapping.
                var service = new TranslationService(locale, null!, null!, locale == "zh-cn"
                    ? EnumLinebreakBehavior.AfterCharacter : EnumLinebreakBehavior.AfterWord);
                var entries = new Dictionary<string, string>();
                foreach (var domain in new[] { "vsslssmod", "game" })
                foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText($"assets/{domain}/lang/{locale}.json"))!)
                    entries[domain + ":" + pair.Key] = pair.Value;
                typeof(TranslationService).GetField("entryCache", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, entries);
                typeof(TranslationService).GetField("loaded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, true);
                Lang.AvailableLanguages[locale] = service;
                Lang.ChangeLanguage(locale);
                if (Lang.Get("handbook-category-vsslssmod") == "handbook-category-vsslssmod") throw new Exception("Native category untranslated.");
                CheckMetricCoverage(paths, locale);
                CheckPanelTips(client, entries, locale);
                foreach (var scale in new[] { 1f, 1.5f, 2f })
                foreach (var width in new[] { 360d, 550d })
                foreach (var path in paths)
                {
                    RuntimeEnv.GUIScale = scale;
                    var page = JsonUtil.FromString<GuiHandbookTextPage>(File.ReadAllText(path))!;
                    var textKey = page.Text;
                    page.Init(client); // Exercise native language lookup and VTML parser.
                    if (page.Text == textKey || page.GetPageText().Text != Lang.Get(textKey)
                        || page.GetPageText().Title.Contains("handbook-")) throw new Exception("Native page failed to localize: " + path);
                    var components = (RichTextComponentBase[])typeof(GuiHandbookTextPage)
                        .GetField("comps", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
                    using var rich = new GuiElementRichtext(null!, components, ElementBounds.Fixed(0, 0, width, 100).WithEmptyParent());
                    rich.CalcHeightAndPositions();
                    // Native inline links can leave an empty wrap line whose padding
                    // extends past the edge. Only nonempty lines draw glyphs.
                    var widest = components.OfType<RichTextComponent>().SelectMany(part => part.Lines)
                        .Where(line => !string.IsNullOrWhiteSpace(line.Text))
                        .MaxBy(line => line.Bounds.X + line.Bounds.Width);
                    if (widest is null || widest.Bounds.X + widest.Bounds.Width > width * scale + 2
                        || !double.IsFinite(rich.Bounds.fixedHeight) || rich.Bounds.fixedHeight <= 100)
                        throw new Exception($"Native handbook clipped/empty: {locale}/{scale}/{width}/{path}: '{widest?.Text}'");
                    // Test-Handbook.ps1 validates target chapters, recipe assets and companion pages.
                    // Check that the native parser preserves every authored link in order.
                    var links = components.OfType<LinkTextComponent>().Select(link => link.Href);
                    var markup = System.Xml.Linq.XElement.Parse("<root>" + Lang.Get(textKey).Replace("<br>", "<br/>") + "</root>");
                    var expected = markup.Descendants("a").Select(link => link.Attribute("href")?.Value).ToArray();
                    if (expected.Length == 0 || expected.Any(href => href?.StartsWith("handbook://", StringComparison.Ordinal) != true)
                        || !links.SequenceEqual(expected))
                        throw new Exception("Native handbook links missing or changed: " + path);
                    // Include the longer metric references, not only the short practical pages.
                    if (scale == 1 && width == 550 && new[] { ":start", ":filter", ":vitals", ":functions", ":environment", ":nutrition-recovery" }
                        .Any(code => page.pageCode.EndsWith(code, StringComparison.Ordinal)))
                    {
                        using var surface = new ImageSurface(Format.Argb32, (int)width, (int)Math.Ceiling(rich.Bounds.fixedHeight) + 8);
                        using var ctx = new Context(surface);
                        ctx.SetSourceRGB(.13, .12, .11); ctx.Paint();
                        previewContext = ctx;
                        foreach (var component in components)
                        {
                            composingLink = component as LinkTextComponent;
                            uploads = 0;
                            component.ComposeElements(ctx, surface);
                        }
                        previewContext = null; composingLink = null;
                        surface.WriteToPng($"{output}/{locale}-{page.pageCode.Split(':')[1]}.png");
                        previews++;
                    }
                    layouts++;
                }
            }
        }
        finally
        {
            RuntimeEnv.GUIScale = originalScale;
            foreach (var pair in saved)
                if (pair.Value is null) Lang.AvailableLanguages.Remove(pair.Key); else Lang.AvailableLanguages[pair.Key] = pair.Value;
            Lang.ChangeLanguage(originalLocale);
        }
        Console.WriteLine($"PASS {paths.Length} native handbook chapters: localization/search text, native VTML links, {layouts} Cairo layouts (2 languages × 3 scales × 2 widths); {previews} rendered previews.");
    }

    private static void CheckPanelTips(ICoreClientAPI client, Dictionary<string, string> entries, string locale)
    {
        foreach (var page in new[] { "body", "environment", "blood-circulation", "disease-recovery",
            "energy-balance", "functions", "thermoregulation" })
        {
            var title = entries["vsslssmod:character-page-" + page];
            if (locale == "zh-cn" ? title.Length != 4 : title.Length > 12)
                throw new Exception("Long or inconsistent C-panel title: " + title);
        }
        var font = CairoFont.WhiteSmallText();
        foreach (var scale in new[] { 1f, 1.5f, 2f })
        {
            RuntimeEnv.GUIScale = scale;
            foreach (var tip in entries.Where(p => p.Key.StartsWith("vsslssmod:panel-tip-")))
            {
                var text = Seraph.Client.TooltipText.Panel("−2.5°C · 50% · 12/20 g\n" + tip.Value, font);
                var parts = VtmlUtil.Richtextify(client, text, font);
                using var rich = new GuiElementRichtext(null!, parts, ElementBounds.Fixed(0, 0, 300, 200).WithEmptyParent());
                rich.CalcHeightAndPositions();
                if (rich.MaxLineWidth > 300 * scale + 1 || !parts.OfType<RichTextComponent>().Any(p =>
                    p.DisplayText.Contains("−2.5°C") && p.Font.Color[1] > p.Font.Color[0] + .2))
                    throw new Exception($"Uncolored or clipped panel value: {locale}/{scale}/{tip.Key}");
            }
        }
    }

    private static void CheckMetricCoverage(string[] paths, string locale)
    {
        // Read the actual panel definitions so a newly displayed row cannot silently
        // miss the handbook. Panel ownership/pinning IDs are not metric names.
        var panel = Assembly.Load("vsslssmod").GetType("Seraph.Client.CharacterPanelIntegration", true)!;
        var keys = panel.GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(f => f.FieldType == typeof(string[]) && f.Name.EndsWith("Keys", StringComparison.Ordinal)
                && f.Name is not ("OwnedKeys" or "PinnableKeys"))
            .SelectMany(f => (string[])f.GetValue(null)!)
            .Concat(new[] { "glycogen", "fatenergy", "gutenergy", "health", "oxygen", "bowel", "ketosis" }).Distinct().ToArray();
        var nutrients = (Seraph.Core.Framework.NutrientDefinition[])panel
            .GetField("DisplayNutrients", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var bodies = string.Join("\n", paths.Select(path => {
            using var page = JsonDocument.Parse(File.ReadAllText(path));
            return Lang.Get(page.RootElement.GetProperty("text").GetString()!);
        }));
        void Require(string labelKey, string helpKey)
        {
            var label = Lang.Get("vsslssmod:" + labelKey);
            var help = Lang.Get("vsslssmod:" + helpKey);
            if (label.Contains("vsslssmod:") || help.Contains("vsslssmod:") || help.Length < 40
                || !bodies.Contains("<strong>" + label + "</strong><br>" + help, StringComparison.Ordinal))
                throw new Exception($"Missing metric reference or handbook/hover mismatch: {locale}/{labelKey}");
        }
        foreach (var key in keys) Require("metric-" + key, "metric-help-" + key);
        foreach (var nutrient in nutrients) Require("nutrient-short-" + nutrient.Id, "nutrition-effect-" + nutrient.Id);
        foreach (var key in keys.Except(["health", "oxygen", "bowel", "ketosis"]).Concat(nutrients.Select(n => n.Id)))
            if (Lang.Get("vsslssmod:panel-tip-" + key).StartsWith("vsslssmod:"))
                throw new Exception($"Missing compact panel tip: {locale}/{key}");
        Console.WriteLine($"PASS {locale}: handbook covers {keys.Length} panel/HUD metrics and {nutrients.Length} nutrient rows with compact C-panel tips.");
    }
}
