using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Icon = (string Id, string Texture, string Tooltip, bool Border, bool Sparkles);

namespace Seraph.Client;

/// <summary>Optional client integration. Only the survival mod interprets clinical state.</summary>
internal sealed class StatusIconPublisher(ICoreClientAPI api)
{
    private const string PublishKey = "seraphstatushud:publish-v1";
    private const string Root = "seraphstatushud:textures/gui/status/";
    private static readonly string[] IconKeys = ["blood", "scent", "smoke", "chemical-gas", "sleep", "defecation", "bcomplex-deficiency",
        "vitamina-deficiency", "vitaminc-deficiency", "bloodtoxicity", "bug", "soiled",
        "dehydration", "hypothermia", "heat-illness", "dysentery", "ketosis", "bone-weakness", "anemia", "darkadaptation"];
    private ServerSnapshot? lastSnapshot;
    private Icon[] published = [];
    private Action<string, Icon[]>? publisher;
    private int lastStage;
    private string? lastLocale;

    internal void Update(ServerSnapshot? snapshot, int darkStage)
    {
        if (snapshot is not { IsSleeping: false, IsClosedEyeResting: false }) darkStage = 0;
        if (snapshot == lastSnapshot && darkStage == lastStage && Lang.CurrentLocale == lastLocale) return;
        lastSnapshot = snapshot;
        lastStage = darkStage;
        lastLocale = Lang.CurrentLocale;
        if (api.ObjectCache?.GetValueOrDefault(PublishKey) is not Action<string, Icon[]> publish) return;
        if (snapshot == null) { published = []; publish("vsslssmod", []); return; }

        var icons = new List<Icon>();
        foreach (var key in IconKeys)
        {
            var titleKey = "status-icon-" + key;
            if (key == "darkadaptation")
            {
                if (darkStage <= 0) continue;
                var ready = darkStage == 2;
                var texture = ready ? "dark-adaptation-open" : "dark-adaptation-close";
                var text = LocalizedText.Get("vsslssmod:" + titleKey) + "\n"
                    + LocalizedText.Get(ready ? "vsslssmod:darkadaptation-ready" : "vsslssmod:darkadaptation-adjusting");
                icons.Add((key, Root + "hansjack/" + texture + ".png", text, false, ready));
                continue;
            }

            var status = snapshot.StatusIcons?.FirstOrDefault(i => i is { Available: true, Active: true } && i.Key == key);
            if (status == null) continue;
            var path = key switch
            {
                "hypothermia" => "ch4ver/cold",
                "heat-illness" => "ch4ver/hot",
                "scent" => "ch4ver/blood-icon",
                "smoke" or "chemical-gas" => "ch4ver/soiled-icon",
                "ketosis" or "bone-weakness" or "anemia" => "hansjack/" + key,
                _ => "ch4ver/" + key + "-icon"
            };
            // Only include live details that add to the localized advice.
            var live = key is "scent" or "sleep" or "defecation" or "bcomplex-deficiency"
                or "vitamina-deficiency" or "vitaminc-deficiency" or "bug" or "dysentery";
            var detail = live && status.Detail is { Length: > 0 } ? "\n" + status.Detail : "";
            var tooltip = LocalizedText.Get("vsslssmod:" + titleKey) + detail + "\n"
                + TooltipText.Help("status-icon-help-" + key, titleKey);
            icons.Add((key, Root + path + ".png", tooltip, false, false));
        }
        if (snapshot.StatusIcons?.FirstOrDefault(i => i is { Available: true, Active: true,
            Key: "med-active" or "med-poison" or "med-withdrawal" }) is { } medicine)
        {
            var warning = medicine.Key != "med-active";
            var texture = warning ? "badge-warning" : "badge-boon";
            icons.Add((medicine.Key, Root + "herbalinfusions/" + texture + ".png",
                LocalizedText.Get("vsslssmod:" + medicine.Key + "-title") + "\n" + medicine.Detail, warning, false));
        }
        if (!snapshot.IsSleeping && double.IsFinite(snapshot.TeaPressureOffset) && snapshot.TeaPressureOffset > 0)
        {
            var tooltip = LocalizedText.Get("vsslssmod:hud-tea-alert", snapshot.TeaPressureOffset * 100);
            icons.Add(("tea-alert", Root + "herbalinfusions/tea-alert.png", tooltip, false, false));
        }
        if (publisher == publish && icons.SequenceEqual(published)) return;
        publisher = publish;
        published = icons.ToArray();
        publish("vsslssmod", published);
    }
}
