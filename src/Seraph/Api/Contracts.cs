using Seraph.Core.Framework;
using Seraph.Core.State;
using Vintagestory.API.Common;

namespace Seraph.Api;

/// <summary>Use a namespaced source and increasing sequence per connected player. Never reuse a sequence.</summary>
public sealed record ActionReceiptV1(string Source, long Sequence);
public sealed record ApiResultV1(bool Success, string Reason);
public sealed record NutrientAmountV1(string Id, string Unit, double Amount, bool Known);
/// <summary>Detached nutrition projection. Micronutrient reserve points are not physical mg.</summary>
public sealed record FoodInfoV1(string Code, bool Mapped, bool HasUnmapped, double MassG, double WaterL,
    double EnergyKJ, double AlcoholG, double SaltG, double EntericHazard, double Spoilage,
    IReadOnlyList<NutrientAmountV1> Nutrients, IReadOnlyDictionary<string, double> Pathogens);
/// <summary>Quantity is item units, or litres when Litres is true. Tools and packaging must be omitted.</summary>
public sealed record FoodIngredientV1(ItemStack Stack, double Quantity, bool Litres = false);
/// <summary>Final mass is for the WHOLE output batch. Only water may change mass; nutrient losses are explicit.</summary>
public sealed record FoodProcessingV1(double? FinalMassG = null, bool Heat = false,
    IReadOnlyDictionary<string, double>? MicronutrientRetention = null);
/// <summary>Detached copies; modifying these never changes the player.</summary>
public sealed record PlayerStateV1(string PlayerUid, string SessionEpoch, long LifeGeneration, string Mode,
    bool OwnsPhysiology, BodyProfile Profile, BodyState Body, FrameworkState Physiology,
    InteractionState Interactions, EnvironmentSample? Environment);
public sealed record ClothingProfileV1(double InsulationClo, double SunShade = 0);
/// <summary>Custom injury evidence. Records a wound, not an additional native HP hit.</summary>
public sealed record InjuryV1(WoundKind Kind, string Region, double Severity, double BleedLps = 0,
    InjuryEvidence Evidence = InjuryEvidence.Verified);
/// <summary>Additional source load per placed solid block. Pathogens use existing pathogen IDs.</summary>
public sealed record PollutionSourceV1(PollutionLoad Load, IReadOnlyDictionary<string, double> Pathogens);
