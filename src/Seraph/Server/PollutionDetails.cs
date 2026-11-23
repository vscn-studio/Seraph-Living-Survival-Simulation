using Seraph.Core.Framework;
using Seraph.Core.State;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    internal sealed record PollutionObservation(MicroclimateResult Sample, EnvironmentSample BeforeAddons, bool SmokeKnown)
    {
        internal PollutionAdjustment[] Adjustments { get; init; } = [];
    }
    internal sealed record PollutionAdjustment(string Provider, double Air, double Environment, double Biological);
    internal sealed record DirtEvent(string Source, double Change, double At);

    private void RecordDirtEvent(Session s, string source, double before)
    {
        var change = s.Framework.Dirtiness - before;
        if (Math.Abs(change) < 1e-12) return;
        s.DirtEvents.Add(new(source, change, ServerSeconds));
        if (s.DirtEvents.Count > 4) s.DirtEvents.RemoveAt(0);
    }

    private string DirtinessDetail(Session s)
    {
        var lines = new List<string>();
        var frame = s.Framework;
        if (!s.PhysiologyAdvancing || s.Environment is null || ServerSeconds - s.LastGoodSampleSeconds > 5)
            lines.Add(L(s.Player, "dirt-flow-paused"));
        else
        {
            // Use the actual sanitation step, including protection expiry and water residue limits.
            // This is a read-only one-second projection; no separate tooltip rate model.
            var context = s.Sanitation with { Moving = s.Player.Entity.ServerControls.TriesToMove };
            var next = Sanitation.Advance(frame, context, 1, out var change, settings.Config.Sanitation);
            void Rate(string source, double delta)
            {
                if (Math.Abs(delta) > 1e-12)
                    lines.Add(L(s.Player, "dirt-source-rate", L(s.Player, "dirt-source-" + source), delta * 360000));
            }
            Rate("ground", change.Ground);
            var pollution = s.Environment.AirPollution + s.Environment.AirbornePathogens;
            if (pollution > 0)
            {
                Rate("smoke", change.Pollution * s.Environment.AirPollution / pollution);
                Rate("biological", change.Pollution * s.Environment.AirbornePathogens / pollution);
            }
            Rate(change.Water > 0 ? "dirty-water" : "water-washing", change.Water);
            Rate("rain", change.Rain);
            if (lines.Count == 0) lines.Add(L(s.Player, "dirt-flow-none"));
            // The one-time jump to the carried-waste floor is shown separately, not as an hourly rate.
            var floorJump = context.CarriesWaste ? Math.Max(0, Sanitation.DirtyThreshold - frame.Dirtiness) : 0;
            lines.Insert(0, L(s.Player, "dirt-net-rate", (next.Dirtiness - frame.Dirtiness - floorJump) * 360000));
            if (context.Immersed) lines.Add(L(s.Player, "dirt-water-residue", context.WaterDirtiness * 100));
            if (frame.Dirtiness >= 1) lines.Add(L(s.Player, "dirt-upper-limit"));
        }
        if (s.Sanitation.CarriesWaste) lines.Add(L(s.Player, "sanitation-carry-floor"));
        if (frame.BathedRemainingGameHours > 0)
            lines.Add(L(s.Player, "sanitation-bathed-protection", frame.BathedRemainingGameHours));
        else if (frame.CleanRemainingGameHours > 0)
            lines.Add(L(s.Player, "sanitation-clean-protection", frame.CleanRemainingGameHours));
        foreach (var entry in s.DirtEvents.Where(e => ServerSeconds - e.At is >= 0 and <= 120).Reverse())
            lines.Add(L(s.Player, "dirt-recent-event", L(s.Player, "dirt-source-" + entry.Source),
                entry.Change * 100, Math.Floor(ServerSeconds - entry.At)));
        return string.Join("\n", lines);
    }

    private string PollutionDetail(Session s, bool air)
    {
        if (s.PollutionObservation is not { } observation || s.Environment is not { } final
            || ServerSeconds - s.LastGoodSampleSeconds > 5)
            return L(s.Player, "pollution-sources-unavailable");
        var lines = new List<string>();
        var baseline = observation.BeforeAddons;
        if (air)
        {
            lines.Add(L(s.Player, observation.SmokeKnown ? "pollution-smoke-reading" : "pollution-smoke-unavailable",
                baseline.AirPollution * 100));
            if (baseline.AirPollution > 0) lines.Add(L(s.Player, "pollution-smoke-origin"));
        }
        else
        {
            var sample = observation.Sample;
            var load = sample.PollutionLoad;
            var local = PollutionModel.Levels(load with { Chemical = 0 }).Water;
            if (local > 0)
            {
                var sources = new List<string>();
                if (load.Fecal > 0) sources.Add(L(s.Player, "pollution-source-fecal"));
                if (load.Animals > 0) sources.Add(L(s.Player, "pollution-source-animals"));
                if (load.Carrion > 0) sources.Add(L(s.Player, "pollution-source-decay"));
                lines.Add(L(s.Player, "pollution-local-sources", string.Join(", ", sources), local * 100));
            }
            if (sample.SoilPathogens > 0)
            {
                lines.Add(L(s.Player, "pollution-soil-source", sample.SoilPathogens * 100));
                lines.Add(L(s.Player, "pollution-soil-decay"));
            }
            if (local > 0 && sample.SoilPathogens > 0) lines.Add(L(s.Player, "pollution-strongest-source"));
            if (local == 0 && sample.SoilPathogens == 0) lines.Add(L(s.Player, "pollution-no-local-source"));
            // Biological air affects hygiene independently of the environmental contamination row.
            lines.Add(L(s.Player, "pollution-biological-air", final.AirbornePathogens * 100));
            if (final.AirbornePathogens > 0) lines.Add(L(s.Player, "pollution-biological-help"));
            if (baseline.AirbornePathogens > 0)
            {
                var sources = new List<string>();
                if (load.Fecal > 0) sources.Add(L(s.Player, "pollution-source-fecal"));
                if (load.Animals > 0) sources.Add(L(s.Player, "pollution-source-animals"));
                if (load.Carrion > 0) sources.Add(L(s.Player, "pollution-source-decay"));
                if (sample.RegionalAirbornePathogens > 0) sources.Add(L(s.Player, "pollution-source-air-residue"));
                if (sources.Count > 0) lines.Add(L(s.Player, "pollution-biological-origin", string.Join(", ", sources)));
            }
        }
        foreach (var adjustment in observation.Adjustments.Take(8))
        {
            var delta = air ? adjustment.Air : adjustment.Environment;
            if (Math.Abs(delta) > 1e-12) lines.Add(L(s.Player, "pollution-addon-change", adjustment.Provider, delta * 100));
            if (!air && Math.Abs(adjustment.Biological) > 1e-12)
                lines.Add(L(s.Player, "pollution-addon-biological", adjustment.Provider, adjustment.Biological * 100));
        }
        return string.Join("\n", lines);
    }
}
