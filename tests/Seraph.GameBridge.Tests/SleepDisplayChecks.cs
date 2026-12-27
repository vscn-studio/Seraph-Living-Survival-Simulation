using System.Reflection;
using System.Text.Json;
using Seraph.Client;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.GameContent;

internal static class SleepDisplayChecks
{
    internal static void Run(ICoreClientAPI api)
    {
        CheckSchedule();
        CheckMemories(api);
        var clock = new ModSleeping { AllSleeping = true, GameSpeedBoost = 200 };
        if (!ClosedEyeRestDisplay.Accelerating(true, false, clock)
            || ClosedEyeRestDisplay.Accelerating(false, false, clock)
            || ClosedEyeRestDisplay.Accelerating(true, true, clock)
            || ClosedEyeRestDisplay.Accelerating(true, false, null)) throw new Exception("Sleep vote display mismatch.");
        clock.AllSleeping = false;
        if (ClosedEyeRestDisplay.Accelerating(true, false, clock)) throw new Exception("Old boost survived end of vote.");
        clock.AllSleeping = true;
        clock.GameSpeedBoost = 0;
        if (ClosedEyeRestDisplay.Accelerating(true, false, clock)) throw new Exception("Vote without speedup shows Zzz.");
        for (var i = 0; i <= 100; i++)
            if (Math.Abs(ClosedEyeRestDisplay.Openness(i / 100d) - (100 - i) / 100d) > 1e-8)
                throw new Exception("Lid opening does not follow pressure.");
        var core = SleepTipDeck.AvailableTips(_ => false);
        var tea = SleepTipDeck.AvailableTips(id => id == "herbalinfusions");
        var all = SleepTipDeck.AvailableTips(_ => true);
        if (core.Length < 48 || all.Length < 144 || tea.Length != core.Length + 2 || !tea.Contains("vsslssmod:sleep-tip-brew")
            || tea.Contains("vsslssmod:sleep-tip-slurry") || all.Distinct().Count() != all.Length)
            throw new Exception("Sleep tips ignore optional mod availability.");
        foreach (var (mod, extra, tip) in new[] { ("vssttmod", "herbalinfusions", "teahouse"), ("vssamod", "vsdirector", "sunset") })
        {
            var key = "vsslssmod:sleep-tip-" + tip;
            if (SleepTipDeck.AvailableTips(id => id == mod).Contains(key)
                || SleepTipDeck.AvailableTips(id => id == extra).Contains(key)
                || !SleepTipDeck.AvailableTips(id => id == mod || id == extra).Contains(key))
                throw new Exception("A combined sleep tip is missing a required mod check.");
        }
        var deck = new SleepTipDeck(_ => true);
        string? previous = null;
        for (int cycle = 0; cycle < 4; cycle++)
        {
            var drawn = new HashSet<string>();
            for (int i = 0; i < all.Length; i++)
            {
                var key = deck.Next();
                if (key == previous || !drawn.Add(key)) throw new Exception("Sleep tip repeated early.");
                previous = key;
            }
            if (!drawn.SetEquals(all)) throw new Exception("Incomplete sleep tip rotation.");
        }
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        foreach (var locale in new[] { "zh-cn", "en" })
        {
            var lang = JsonSerializer.Deserialize<Dictionary<string,string>>(
                File.ReadAllText(Path.Combine(root, $"assets/vsslssmod/lang/{locale}.json")))!;
            var lines = all.Select(key => lang[key.Split(':')[1]]).ToArray();
            if (lines.Any(string.IsNullOrWhiteSpace) || lines.Distinct().Count() != all.Length
                || lang.Keys.Count(key => key.StartsWith("sleep-tip-")) != all.Length)
                throw new Exception("Missing, duplicate or unreachable sleep tip.");
        }
        Console.WriteLine($"PASS sleep pressure eye, native boost gating and {all.Length} localized mod-aware tips");
    }

    private static void CheckSchedule()
    {
        var schedule = new DreamCaptureSchedule();
        bool CanStart(double day, int fps, int seconds = 3)
        {
            for (int i = 0; i < fps * seconds; i++)
                if (schedule.CanSample(day, 1f / fps)) return true;
            return false;
        }
        const double now = 12.875;
        schedule.Restore(now, null);
        if (CanStart(now, 24) || schedule.CanSample(now, float.NaN) || CanStart(now, 60, 1)
            || schedule.CanSample(now, .09f) || CanStart(now, 60, 1) || !CanStart(now, 60))
            throw new Exception("Low FPS, warmup or a long frame bypassed the performance gate.");
        if (schedule.CanSample(now, .08f)) throw new Exception("A stutter did not stop the clip.");
        for (int gap = 1; gap <= 7; gap++)
        {
            schedule.Complete(now, gap);
            if (schedule.DueDay != now + gap || CanStart(now + gap - .001, 90))
                throw new Exception("A calendar day boundary shortened the sampling interval.");
            var due = schedule.DueDay;
            schedule = new();
            schedule.Restore(now + .01, due);
            if (CanStart(now + .95, 144) || CanStart(due, 25) || !CanStart(due, 30, 5))
                throw new Exception("Reconnect or low FPS changed the due date.");
        }
        schedule.Complete(now, 0);
        if (schedule.DueDay != now + 1 || !CanStart(now + 100, 60)) throw new Exception("Minimum gap or jump failed.");
        schedule.Complete(now + 100, 100);
        if (schedule.DueDay != now + 107 || CanStart(now + 100, 60)) throw new Exception("Overdue samples accumulated.");
        Console.WriteLine("PASS dream schedule: 1-7 full game days, reconnect, jumps, low FPS, stalls and recovery");
    }

    private static void CheckMemories(ICoreClientAPI api)
    {
        ServerSnapshot? state = new() { SessionEpoch = "world", LifeGeneration = 7 };
        using var memories = new DreamMemories(api, () => state);
        void Tick() => memories.OnRenderFrame(.1f, EnumRenderStage.AfterBlit);
        Tick();
        // Seed a completed clip with dummy texture handles without requiring GL.
        FieldInfo Field(string name) => typeof(DreamMemories).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        Field("count").SetValue(memories, 1);
        Field("next").SetValue(memories, 1);
        Field("frame").SetValue(memories, 2);
        Array.Fill((int[])Field("textures").GetValue(memories)!, 15);
        state = null;
        Tick();
        state = new() { SessionEpoch = "world", LifeGeneration = 7, IsSleeping = true };
        if ((int)Field("frame").GetValue(memories)! != 0 || memories.Recall(state, 5).First != 15)
            throw new Exception("A snapshot gap lost a completed clip or retained an unfinished one.");
        if (memories.RequestSample(state)) throw new Exception("An admin captured during sleep.");
        state.IsSleeping = false;
        if (!memories.RequestSample(state) || memories.RequestSample(state))
            throw new Exception("Manual sampling did not override the cooldown exactly once.");
        state.IsSleeping = true;
        Tick();
        if ((bool)Field("manual").GetValue(memories)! || memories.Recall(state, 5).First != 15)
            throw new Exception("Sleep did not abort manual capture while retaining the old dream.");
        state.SessionEpoch = "other";
        if (memories.Recall(state, 5) != default) throw new Exception("Dream crossed worlds.");
        state.SessionEpoch = "world";
        state.LifeGeneration++;
        if (memories.Recall(state, 5) != default) throw new Exception("Dream crossed lives.");
        Tick();
        if (memories.Recall(state, 5) != default) throw new Exception("New life recovered an old clip.");
        Console.WriteLine("PASS dream clips survive snapshot gaps and respect life and world boundaries");
    }
}
