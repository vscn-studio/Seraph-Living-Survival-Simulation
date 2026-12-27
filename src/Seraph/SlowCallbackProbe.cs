using System.Diagnostics;
using Vintagestory.API.Common;

namespace Seraph;

/// <summary>Times work inside callbacks, never the gap between callbacks (pause/loading).</summary>
internal sealed class SlowCallbackProbe(string name, double thresholdMs = SlowCallbackProbe.ThresholdMs)
{
    private readonly string kometName = "vsslssmod:" + name;
    private readonly double threshold = thresholdMs;
    internal const double ThresholdMs = 250;
    internal const double ReportIntervalMs = 30000;
    private double lastReportMs = double.NegativeInfinity;
    private int suppressed;
    private double suppressedMaximumMs;

    internal Measurement Measure(ICoreAPI api) => new(this, api);

    // Explicit monotonic completion time also permits deterministic throttle tests.
    internal void Record(ICoreAPI api, double durationMs, double completedMs, double processPauseMs = 0, long threadBytes = 0)
    {
        if (!double.IsFinite(durationMs) || durationMs < threshold || !double.IsFinite(completedMs)) return;
        if (completedMs - lastReportMs < ReportIntervalMs)
        {
            suppressed++;
            suppressedMaximumMs = Math.Max(suppressedMaximumMs, durationMs);
            return;
        }
        lastReportMs = completedMs;
        api.Logger?.Warning("[vsslssmod] Slow callback {0}: {1:0.0} ms elapsed inside callback; previous suppressed={2}, max={3:0.0} ms. Process GC pause delta={4:0.0} ms, thread allocated={5} B. Elapsed includes waits/descheduling.",
            name, durationMs, suppressed, suppressedMaximumMs, processPauseMs, threadBytes);
        suppressed = 0;
        suppressedMaximumMs = 0;
    }

    internal readonly struct Measurement : IDisposable
    {
        private readonly SlowCallbackProbe probe;
        private readonly ICoreAPI api;
        private readonly long start;
        private readonly Diagnostics.PerformanceCapture? capture;
        private readonly Diagnostics.KometTimingBridge.Scope komet;
        private readonly long allocated;
        private readonly TimeSpan processPause;
        internal Measurement(SlowCallbackProbe probe, ICoreAPI api)
        {
            this.probe = probe; this.api = api;
            capture = Diagnostics.PerformanceContext.Get(api);
            komet = Diagnostics.KometTimingBridge.Begin(probe.kometName);
            allocated = GC.GetAllocatedBytesForCurrentThread();
            processPause = GC.GetTotalPauseDuration();
            start = Stopwatch.GetTimestamp();
        }
        public void Dispose()
        {
            var end = Stopwatch.GetTimestamp();
            var ms = (end - start) * 1000d / Stopwatch.Frequency;
            // Process-wide GC counters update at collection boundaries. Their delta is context,
            // not a precise overlap with this callback or a measure of its CPU time.
            var pauseMs = ms >= probe.threshold ? (GC.GetTotalPauseDuration() - processPause).TotalMilliseconds : 0;
            var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            capture?.Add(probe.kometName, ms, bytes, ms >= 50);
            komet.Dispose();
            probe.Record(api, ms, end * 1000d / Stopwatch.Frequency, pauseMs, bytes);
        }
    }
}
