namespace Seraph.Core.Framework;

/// <summary>Mechanical filtration/adsorption; dissolved salt and temperature are conserved.</summary>
public static class WaterFiltration
{
    public const double MediaLifeL = 160;
    public const double ClothLifeL = 80;
    public const double ReservoirL = 10;
    public const double FlowLPerSecond = .05;
    public const double ClothFlowLPerSecond = .08;
    public const double DrainFlowLPerSecond = .1;

    public static WaterBatch Process(WaterBatch input, bool layeredFilter, bool cloth)
    {
        if (input.Validate() is { } error) throw new ArgumentException(error, nameof(input));
        if (layeredFilter && !cloth) throw new ArgumentException("A layered filter requires all three layers.");
        // An unlined diversion pot transports water without treating it again.
        if (!layeredFilter && !cloth) return input;
        var solids = layeredFilter ? .04 : .45;
        var biological = layeredFilter ? .05 : .8;
        return input with
        {
            Turbidity = input.Turbidity * solids,
            BaselineTurbidity = input.NaturalTurbidity * solids,
            PathogensPerL = PathogenLoads.Scale(input.PathogensPerL, biological),
            EntericHazardPerL = input.EntericHazardPerL * biological,
            ChemicalHazardPerL = 0,
            // Filtering cannot certify water as sterile, or remove its dissolved salt.
            Unverified = true,
            Source = layeredFilter ? "filtered" : "settled",
            TreatmentStage = layeredFilter ? WaterTreatmentStage.Filtered : input.TreatmentStage
        };
    }

    public static double TransferVolume(double storedL, double freeL, double seconds, double mediaRemainingL, bool requiresMedia,
        double flowLPerSecond = FlowLPerSecond)
    {
        if (new[] { storedL, freeL, seconds, mediaRemainingL, flowLPerSecond }.Any(x => !double.IsFinite(x) || x < 0)) return 0;
        return Math.Max(0, Math.Min(Math.Min(storedL, freeL),
            Math.Min(flowLPerSecond * Math.Min(seconds, 2), requiresMedia ? mediaRemainingL : ReservoirL)));
    }
}
