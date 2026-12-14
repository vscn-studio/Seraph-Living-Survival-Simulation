using System.Text.Json;
using Vintagestory.API.Server;

namespace Seraph.Server;

// Times are normalized calendar hours advanced while the world is running.
// Persist the clock with the spans so neither restarts nor /time commands grant credit.
internal sealed class SleepAllowance
{
    private const string Key = "vsslssmod:sleep-allowance-v1";
    private const double Window = 24, Limit = 10, Epsilon = 1e-8;
    private readonly record struct Span(double Start, double End);
    private sealed record History(double Now, Span[] Spans);
    private readonly List<Span> spans = [];
    private double now, used;

    internal double Remaining => Math.Max(0, Limit - used);
    // At the leading edge of yesterday's sleep, each new minute replaces one expiring minute.
    internal bool Available => Remaining > Epsilon || used <= Limit + Epsilon && spans.Count > 0
        && spans[0].Start <= now - Window + Epsilon;

    internal void Advance(double hours, bool accelerated)
    {
        if (!(hours > 0) || !double.IsFinite(hours)) return;
        var start = now;
        now += hours;
        if (accelerated)
        {
            if (spans.Count > 0 && spans[^1].End == start)
                spans[^1] = spans[^1] with { End = now };
            else spans.Add(new(start, now));
            used += hours;
        }
        var cutoff = now - Window;
        while (spans.Count > 0 && spans[0].Start < cutoff)
        {
            var first = spans[0];
            used -= Math.Min(first.End, cutoff) - first.Start;
            if (first.End <= cutoff) spans.RemoveAt(0);
            else spans[0] = first with { Start = cutoff };
        }
        if (spans.Count == 0) now = used = 0;
    }

    internal void Save(ISaveGame save) =>
        save.StoreData(Key, JsonSerializer.SerializeToUtf8Bytes(new History(now, [.. spans])));

    internal void Load(ISaveGame save)
    {
        if (save.GetData(Key) is not { } bytes) return;
        var data = JsonSerializer.Deserialize<History>(bytes);
        if (data?.Spans is null || !double.IsFinite(data.Now) || data.Now < 0)
            throw new InvalidDataException("Invalid sleep allowance.");
        double end = Math.Max(0, data.Now - Window);
        foreach (var span in data.Spans)
        {
            if (!(span.Start >= end && span.End > span.Start && span.End <= data.Now))
                throw new InvalidDataException("Invalid sleep intervals.");
            end = span.End;
        }
        now = data.Now;
        spans.Clear();
        spans.AddRange(data.Spans);
        used = spans.Sum(s => s.End - s.Start);
    }
}
