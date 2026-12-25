using Seraph.Core.Framework;

internal static class ScentChecks
{
    internal static void Run()
    {
        Require(ScentModel.BaseRange(ScentKind.Carcass) == 60);
        Require(ScentModel.BaseRange(ScentKind.Offal) == 50);
        Require(ScentModel.BaseRange(ScentKind.Blood) == 45);
        Require(ScentModel.BaseRange(ScentKind.RawMeat) == 40);
        Require(ScentModel.BaseRange(ScentKind.Marrow) == 35);
        Require(ScentModel.BaseRange(ScentKind.RawFish) == 30);
        Require(ScentModel.WindMultiplier(1, 0, 2, 0) == 1.5);
        Require(ScentModel.WindMultiplier(1, 0, -2, 0) == .5);
        Require(ScentModel.WindMultiplier(1, 0, 0, 2) == 1);
        Require(ScentModel.WindMultiplier(1, 0, 0, 0) == 1);
        Require(Math.Abs(ScentModel.EffectiveRange(ScentKind.RawMeat, .7, .45, 1) - 12.6) < 1e-9);
        Require(ScentModel.WindMultiplier(1, 0, .1, 0) == 1.05);
        Require(ScentModel.QuantityFactor(1) == 1 && ScentModel.QuantityFactor(2) > 1);
        Require(ScentModel.QuantityFactor(int.MaxValue) <= 1.4 && ScentModel.QuantityFactor(20, 10, 1, 80) <= 2);
        Require(ScentModel.QuantityFactor(1, 2) > 1 && ScentModel.QuantityFactor(1, decay: .5) > 1
            && ScentModel.QuantityFactor(1, temperature: -5) < 1);
        Require(ScentModel.TrailLifetimeGameHours(0, false) == 3);
        Require(ScentModel.TrailLifetimeGameHours(.2, false) == .75);
        Require(ScentModel.TrailLifetimeGameHours(0, true) == 6);
        Require(ScentModel.TrailLifetimeGameHours(.2, true) == 6);
        Require(ScentModel.RemainingLife(1.5, 3, .75) == .375);
        Require(ScentModel.RemainingLife(.375, .75, 6) == 3);
        Require(ScentModel.RemainingLife(0, 3, 6) == 0);
        Require(ScentModel.FuelRepellentMultiplier("game:peat") == 1.4);
        Require(ScentModel.FuelRepellentMultiplier("game:coal") == 1.3);
        Require(ScentModel.FuelRepellentMultiplier("game:charcoal") == .7);
        foreach (var species in new[] { "gazelle", "sheep-bighorn", "sheep-mouflon", "bear-panda", "hare", "deer", "goat" })
            Require(ScentModel.ResponseForAnimal($"game:{species}-adult-female") == ScentResponse.Avoid);
        foreach (var species in new[] { "hyena-spotted", "wolf-eurasian", "fox-red", "raccoon-common" })
            Require(ScentModel.ResponseForAnimal($"game:{species}-baby-male") == ScentResponse.Curious);
        Require(ScentModel.ResponseForAnimal("game:tameddeer-elk-adult-male") == ScentResponse.Ignore);
        Require(ScentModel.ResponseForAnimal("game:wolf") == ScentResponse.Aggressive);
        Require(ScentModel.ResponseForAnimal("wildlife:fox") == ScentResponse.Curious);
        Require(ScentModel.ResponseForAnimal("game:deer") == ScentResponse.Avoid);
        Require(ScentModel.ResponseForAnimal("game:fish-wolf-adult") == ScentResponse.Ignore);
        Require(ScentModel.ResponseForAnimal("game:domestic-pig") == ScentResponse.Ignore);
        Require(ScentModel.ResponseForAnimal("game:chicken") == ScentResponse.Ignore);
        Require(ScentModel.ResponseForAnimal("game:vulture") == ScentResponse.Curious);
        Require(ScentModel.BaseRange(ScentKind.Compost) == 15 && ScentModel.BaseRange(ScentKind.Rot) == 25);
        Require(ScentModel.CooldownReady(10, 2, 8));
        Require(!ScentModel.CooldownReady(9.99, 2, 8));
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new Exception("Scent model invariant failed.");
    }
}
