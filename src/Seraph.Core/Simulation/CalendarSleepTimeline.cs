namespace Seraph.Core.Simulation;

public readonly record struct SleepSurface(double Quality, double InsulationClo = 0, double Breathability = 0,
    double BlanketCoverage = 0);

public readonly record struct CalendarSleepPeriod(double Hours, bool Sleeping, SleepSurface Surface)
{
    public CalendarSleepPeriod(double hours, bool sleeping, double bedQuality) : this(hours, sleeping, new SleepSurface(bedQuality)) { }
    public double BedQuality => Surface.Quality;
}

/// <summary>Retains sleep/wake boundaries between calendar settlement callbacks.</summary>
public sealed class CalendarSleepTimeline
{
    private readonly Queue<CalendarSleepPeriod> changes = new();
    private CalendarSleepPeriod current = new(0, false, 1);

    public void Reset(bool isSleeping, double bedQuality) => Reset(isSleeping, new SleepSurface(bedQuality));
    public void Reset(bool isSleeping, SleepSurface surface)
    {
        changes.Clear();
        current = new(0, isSleeping, isSleeping ? surface : new SleepSurface(1));
    }

    public void Observe(double hours, bool isSleeping, double bedQuality) => Observe(hours, isSleeping, new SleepSurface(bedQuality));
    public void Observe(double hours, bool isSleeping, SleepSurface surface)
    {
        if (!double.IsFinite(hours)) return;
        if (!isSleeping) surface = new(1);
        var last = changes.Count > 0 ? changes.Last() : current;
        if (last.Sleeping == isSleeping && last.Surface == surface) return;
        changes.Enqueue(new(hours, isSleeping, surface));
    }

    public IReadOnlyList<CalendarSleepPeriod> Consume(double startHours, double endHours)
    {
        if (!double.IsFinite(startHours) || !double.IsFinite(endHours) || endHours < startHours)
            throw new ArgumentOutOfRangeException(nameof(endHours));
        var periods = new List<CalendarSleepPeriod>();
        var cursor = startHours;
        while (changes.TryPeek(out var change) && change.Hours <= endHours)
        {
            changes.Dequeue();
            if (change.Hours > cursor)
                periods.Add(current with { Hours = change.Hours - cursor });
            cursor = Math.Max(cursor, change.Hours);
            current = change;
        }
        if (endHours > cursor) periods.Add(current with { Hours = endHours - cursor });
        return periods;
    }
}
