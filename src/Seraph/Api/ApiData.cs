using System.Text.Json;
using System.Runtime.CompilerServices;
using Seraph.Core.Framework;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.Api;

internal static class ApiData
{
    internal static bool In(double value, double min, double max) => double.IsFinite(value) && value >= min && value <= max;
    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    internal static void Code(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 96 || !code.Contains(':')
            || code.Contains('*') || new AssetLocation(code).ToString() != code)
            throw new ArgumentException("Expected an exact namespaced code.");
    }
    internal static void Amount(double amount, double max = 10000)
    {
        if (!double.IsFinite(amount) || amount <= 0 || amount > max) throw new ArgumentOutOfRangeException(nameof(amount));
    }
    internal static float? LiquidUnits(ItemStack stack, bool litres)
    {
        var units = BlockLiquidContainerBase.GetContainableProps(stack)?.ItemsPerLitre;
        if (units is { } value && (!float.IsFinite(value) || value <= 0)) throw new ArgumentException("Invalid liquid units.");
        if (litres && units is null) throw new ArgumentException("Litres require a liquid portion, not a container.");
        return units;
    }
    internal static FoodProfile Profile(FoodProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (FoodCatalog.ValidateProfiles([profile]) is { } error) throw new ArgumentException(error);
        foreach (var code in profile.Codes) Code(code); // v1 registrations are explicit; no ambiguous wildcard ownership.
        if (profile.PortionMethod != "explicit") throw new ArgumentException("API profiles require an explicit portion mass.");
        return Copy(profile);
    }
    internal static FoodInfoV1 Info(FoodDose dose) => new(dose.Code, dose.Mapped, dose.HasUnmapped,
        dose.MassG, dose.WaterL, dose.EnergyKJ, dose.AlcoholG, dose.SaltG, dose.EntericHazard, dose.Spoilage,
        Array.AsReadOnly(Nutrients.All.Select((n, i) => (n, i)).Where(x => x.n.Id is not ("d" or "k"))
            .Select(x => new NutrientAmountV1(x.n.Id, x.n.Unit, dose.Nutrients[x.i], dose.Known[x.i])).ToArray()),
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(new Dictionary<string, double>(dose.PathogenDose)));

    // Keys belong to a loaded world; disposing/reloading a world cannot leak registrations into another world.
    internal static readonly ConditionalWeakTable<CollectibleObject, WaterBatch> Waters = new();
    internal static readonly ConditionalWeakTable<CollectibleObject, ClothingProfileV1> Clothing = new();
    internal static readonly ConditionalWeakTable<CollectibleObject, PollutionSourceV1> Pollution = new();
}

internal sealed class ApiReceipts
{
    private readonly Dictionary<string, long> sequences = new(StringComparer.Ordinal);
    internal bool Accept(ActionReceiptV1 receipt)
    {
        ApiData.Code(receipt.Source);
        if (receipt.Sequence <= 0) throw new ArgumentOutOfRangeException(nameof(receipt));
        if (sequences.TryGetValue(receipt.Source, out var previous))
        { if (receipt.Sequence <= previous) return false; }
        else if (sequences.Count >= 128) return false;
        sequences[receipt.Source] = receipt.Sequence;
        return true;
    }
}
