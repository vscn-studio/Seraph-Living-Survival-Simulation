using Seraph.Api;
using Seraph.Core.Framework;
using Vintagestory.API.Server;

namespace Seraph.Server;

internal sealed partial class ServerCoordinator
{
    internal SeraphModSystem? AddonOwner { get; init; }
    internal void AddFoodProfile(FoodProfile profile, bool replace)
    {
        var copy = ApiData.Profile(profile);
        if (!replace && foods.Foods.Any(p => p.Codes.Intersect(copy.Codes).Any()))
            throw new ArgumentException("Food code exists; replacing it requires replaceExisting: true.");
        var next = ApiData.Copy(foods);
        if (replace)
            next.Foods = next.Foods.Select(p => { p.Codes = p.Codes.Except(copy.Codes).ToArray(); return p; }).Where(p => p.Codes.Length > 0).ToArray();
        next.Foods = [copy, .. next.Foods];
        if (next.Validate() is { } error) throw new ArgumentException(error);
        if (System.Text.Json.JsonSerializer.Serialize(next).Length > 1048576) throw new ArgumentException("Food catalog exceeds network budget.");
        foods = next;
        foreach (var session in sessions.Values) session.FoodCatalogSent = false;
    }
    internal PlayerStateV1? AddonState(IServerPlayer player)
        => Current(player, out var s) ? ApiData.Copy(new PlayerStateV1(player.PlayerUID, s.Epoch, s.LifeGeneration,
            settings.Config.Mode, OwnsPhysiology(player.Entity), s.Profile, s.State, s.Framework, s.Interactions, s.Environment)) : null;

    internal double AddonFoodCapacity(IServerPlayer player, FoodDose dose)
        => ReadyForAction(player, out _) && OwnsPhysiology(player.Entity) && dose.Mapped ? FoodCapacity(player.Entity, dose) : 0;

    internal ApiResultV1 AddonFood(IServerPlayer player, ActionReceiptV1 receipt, FoodDose dose)
    {
        if (AddonFoodCapacity(player, dose) < 1 - 1e-6) return new(false, "unavailable-or-full");
        var session = SessionFor(player.Entity);
        if (!session.AddonReceipts.Accept(receipt)) return new(false, "duplicate-or-source-limit");
        var before = session.Framework.EventSequence;
        CreditFood(player.Entity, dose);
        return session.Framework.EventSequence > before ? new(true, "accepted") : new(false, "intake-rejected");
    }
    internal ApiResultV1 AddonWork(IServerPlayer player, ActionReceiptV1 receipt, ExertionKind kind, double seconds)
    {
        if (!ReadyForAction(player, out var s) || !OwnsPhysiology(player.Entity)) return new(false, "unavailable");
        if (s.SprintExhausted || !EffectiveFunctions(s).CanUseActiveHand) return new(false, "action-restricted");
        if (!s.AddonReceipts.Accept(receipt)) return new(false, "duplicate-or-source-limit");
        ChargeWork(player.Entity, kind, seconds);
        ProjectPhysiology(player.Entity); SendSnapshot(s);
        return new(true, "accepted");
    }
    internal ApiResultV1 AddonExposure(IServerPlayer player, ActionReceiptV1 receipt, ExposureRoute route, IReadOnlyDictionary<string, double> hazard)
    {
        if (!ReadyForAction(player, out var s) || !OwnsPhysiology(player.Entity) || !settings.Config.EnableClinicalEffects)
            return new(false, "unavailable");
        if (!s.AddonReceipts.Accept(receipt)) return new(false, "duplicate-or-source-limit");
        var units = hazard.ToDictionary(p => p.Key, p => ExposureBarriers.ContactUnits(p.Value, 1));
        s.Framework = ExposureBarriers.Add(frameworkKernel, s.Framework, route, units, receipt.Source);
        ProjectPhysiology(player.Entity); SendSnapshot(s);
        return new(true, "accepted");
    }
    internal ApiResultV1 AddonDrink(IServerPlayer player, ActionReceiptV1 receipt, WaterBatch available,
        double servingL, Func<double, bool> take, Action restore)
    {
        if (!ReadyForAction(player, out var s) || !OwnsPhysiology(player.Entity)) return new(false, "unavailable");
        if (!s.AddonReceipts.Accept(receipt)) return new(false, "duplicate-or-source-limit");
        var result = CommitWater(s, new(available, "addon-water", take, restore), servingL);
        var success = result.Status == Vintagestory.API.Common.EnumCommandStatus.Success;
        if (success) { ProjectPhysiology(player.Entity); SendSnapshot(s); }
        return new(success, success ? "accepted" : "water-rejected");
    }
    internal ApiResultV1 AddonInjury(IServerPlayer player, ActionReceiptV1 receipt, InjuryV1 injury)
    {
        if (!ReadyForAction(player, out var s) || !OwnsBleeding(player.Entity)
            || !settings.Config.EnableWoundTracking || !settings.Config.EnableClinicalEffects) return new(false, "unavailable");
        if (!s.AddonReceipts.Accept(receipt)) return new(false, "duplicate-or-source-limit");
        var result = frameworkKernel.RecordInjury(s.Framework, new(s.Epoch + ":addon:" + (s.Framework.EventSequence + 1),
            injury.Kind, injury.Region, injury.Severity, injury.Evidence, s.State.ElapsedBioSeconds, injury.BleedLps));
        if (!result.Accepted) return new(false, "injury-rejected");
        s.Framework = result.State;
        ProjectPhysiology(player.Entity); SendSnapshot(s);
        return new(true, "accepted");
    }
}
