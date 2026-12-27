namespace Seraph.Core.Framework;

public enum ScentResponse : byte
{
    Ignore,
    Aggressive,
    Curious,
    Avoid
}

[Flags]
public enum FoodChainRole : byte
{
    None = 0,
    Herbivore = 1,
    Predator = 2,
    Scavenger = 4,
    Omnivore = 8,
    SmallPrey = 16
}

public enum ScentKind : byte
{
    Carcass,
    Offal,
    Blood,
    RawMeat,
    Marrow,
    RawFish,
    Rot,
    Compost,
    Trail,
    Bait
}

public static class ScentModel
{
    public const double CarcassRange = 60;
    public const double OffalRange = 50;
    public const double BloodRange = 45;
    public const double RawMeatRange = 40;
    public const double MarrowRange = 35;
    public const double RawFishRange = 30;
    public const double DefaultTrailLifeGameHours = 3;
    public const double DefaultTrailIntervalSeconds = 10;
    public const double DefaultAnimalCooldownSeconds = 8;

    public static FoodChainRole FoodRole(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return FoodChainRole.None;
        var path = code[(code.IndexOf(':') + 1)..].ToLowerInvariant();
        if (Has(path, "mouse", "rat", "vole", "shrew", "mole", "hamster", "gerbil", "guinea", "chipmunk", "jerboa", "muskrat", "nutria", "prairie-dog", "marmot", "squirrel", "rabbit", "hare", "pigeon", "mallard", "duck", "goose", "chicken", "quail", "pheasant", "fish", "crab", "frog"))
            return FoodChainRole.SmallPrey | FoodChainRole.Herbivore;
        if (Has(path, "deer", "elk", "moose", "gazelle", "sheep", "goat", "horse", "donkey", "mule", "bison", "buffalo", "cow", "yak", "camel", "alpaca", "llama", "tapir", "capybara", "kangaroo", "ostrich")) return FoodChainRole.Herbivore;
        if (Has(path, "wolf", "cougar", "puma", "lynx", "bobcat", "lion", "tiger", "leopard", "jaguar", "cheetah", "hyena", "coyote", "jackal", "crocodile", "alligator", "snake", "hawk", "falcon", "kestrel", "weasel", "stoat", "polecat")) return FoodChainRole.Predator;
        if (Has(path, "bear")) return FoodChainRole.Predator | FoodChainRole.Omnivore | FoodChainRole.Scavenger;
        if (Has(path, "fox", "badger", "raccoon", "boar", "pig", "hog", "skunk", "opossum", "wolverine", "marten", "mink", "crow", "raven", "vulture", "eagle", "owl", "gull", "monkey", "primate"))
            return FoodChainRole.Omnivore | FoodChainRole.Scavenger | (Has(path, "eagle", "owl") ? FoodChainRole.Predator : FoodChainRole.None);
        return FoodChainRole.None;
    }

    public static bool IsJuvenile(string? code)
        => !string.IsNullOrWhiteSpace(code) && JuvenilePath(code[(code.IndexOf(':') + 1)..]);

    private static bool JuvenilePath(string path) => Has(path,
            "-baby-", "-juvenile-", "-pup-", "-cub-", "-calf-", "-fawn-", "-young-", "-chick-", "-kid-", "-lamb-");

    public static double AgeMobility(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return 1;
        var path = code[(code.IndexOf(':') + 1)..];
        if (JuvenilePath(path)) return .72;
        if (Has(path, "elder", "old", "aged")) return .84;
        return 1;
    }

    public static bool CanHunt(string? predator, string? prey)
    {
        var hunter = FoodRole(predator);
        var target = FoodRole(prey);
        if ((hunter & (FoodChainRole.Predator | FoodChainRole.Omnivore)) == 0
            || (target & (FoodChainRole.Herbivore | FoodChainRole.SmallPrey)) == 0) return false;
        if (IsJuvenile(predator)) return false;
        var h = (predator ?? "").ToLowerInvariant();
        var p = (prey ?? "").ToLowerInvariant();
        if (h.Contains("eagle") || h.Contains("owl") || h.Contains("hawk") || h.Contains("falcon") || h.Contains("kestrel")) return target.HasFlag(FoodChainRole.SmallPrey);
        if (h.Contains("fox") || h.Contains("raccoon") || h.Contains("badger") || h.Contains("marten") || h.Contains("mink")) return target.HasFlag(FoodChainRole.SmallPrey);
        if (h.Contains("bear")) return true;
        if (p.Contains("rabbit") || p.Contains("hare") || p.Contains("mouse") || p.Contains("rat") || p.Contains("squirrel")
            || p.Contains("chicken") || p.Contains("raccoon") || p.Contains("goose") || p.Contains("duck")) return true;
        if (p.Contains("deer") || p.Contains("elk") || p.Contains("moose") || p.Contains("gazelle")
            || p.Contains("sheep") || p.Contains("goat") || p.Contains("pig") || p.Contains("boar"))
            return !h.Contains("fox") && !h.Contains("raccoon") && !h.Contains("badger");
        return IsJuvenile(prey);
    }

    public static ScentResponse ResponseForAnimal(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return ScentResponse.Ignore;
        var path = code[(code.IndexOf(':') + 1)..];
        // Juveniles keep their native herd behaviour. Only the adults hunt.
        if (path.StartsWith("bear-panda-", StringComparison.Ordinal) || path.StartsWith("pig-", StringComparison.Ordinal) && path.Contains("-baby-"))
            return ScentResponse.Avoid;
        if (path.StartsWith("boar-", StringComparison.Ordinal) && path.Contains("-baby-")) return ScentResponse.Avoid;
        if (path.Contains("-baby-") && (path.StartsWith("wolf-", StringComparison.Ordinal) || path.StartsWith("hyena-", StringComparison.Ordinal)))
            return ScentResponse.Curious;
        if (Has(path, "fish", "crab", "chicken", "domestic", "tamed", "butterfly", "beetle", "spider", "piglet-pet", "hedgehog", "pigeon")) return ScentResponse.Ignore;
        if (path.StartsWith("sheep-bighorn-", StringComparison.Ordinal) || path.StartsWith("sheep-mouflon-", StringComparison.Ordinal)) return ScentResponse.Avoid;
        // Modded open-country prey and small prey animals still react to nearby
        // carrion/fire, while retaining their own native flee and herd tasks.
        if (Has(path, "mouse", "rat", "vole", "shrew", "mole", "hamster", "gerbil", "guinea", "chipmunk", "jerboa", "muskrat", "nutria", "prairie-dog", "marmot", "squirrel", "rabbit", "hare", "horse", "donkey", "mule", "goose", "duck", "mallard", "greylag", "crane", "heron", "quail", "pheasant", "frog"))
            return ScentResponse.Avoid;
        if (Has(path, "wolf", "bear", "hyena", "cougar", "puma", "lynx", "bobcat", "lion", "tiger", "leopard", "jaguar", "coyote", "jackal")) return ScentResponse.Aggressive;
        if (Has(path, "boar")) return ScentResponse.Aggressive;
        if (Has(path, "fox", "pig", "hog", "badger", "skunk", "opossum", "wolverine", "marten", "mink",
            "vulture", "raven", "crow", "raccoon", "eagle", "gull", "owl", "monkey", "primate")) return ScentResponse.Curious;
        if (Has(path, "deer", "elk", "moose", "goat", "rabbit", "hare", "gazelle")) return ScentResponse.Avoid;
        return ScentResponse.Ignore;
    }

    private static bool Has(string value, params ReadOnlySpan<string> tokens)
    {
        foreach (var token in tokens)
            if (value.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static double BaseRange(ScentKind kind) => kind switch
    {
        ScentKind.Carcass => CarcassRange,
        ScentKind.Offal => OffalRange,
        ScentKind.Blood => BloodRange,
        ScentKind.RawMeat => RawMeatRange,
        ScentKind.Marrow => MarrowRange,
        ScentKind.RawFish => RawFishRange,
        ScentKind.Rot or ScentKind.Bait => 25,
        ScentKind.Compost => 15,
        ScentKind.Trail => RawMeatRange,
        _ => 0
    };

    public static double WindMultiplier(double sourceToObserverX, double sourceToObserverZ,
        double windX, double windZ)
    {
        var distance = Math.Sqrt(sourceToObserverX * sourceToObserverX + sourceToObserverZ * sourceToObserverZ);
        var wind = Math.Sqrt(windX * windX + windZ * windZ);
        if (!double.IsFinite(distance) || !double.IsFinite(wind) || distance <= 1e-9 || wind <= 1e-6) return 1;
        var alignment = Math.Clamp((sourceToObserverX * windX + sourceToObserverZ * windZ) / (distance * wind), -1, 1);
        return Math.Clamp(1 + alignment * .5 * Math.Min(1, wind), .5, 1.5);
    }

    public static double EffectiveRange(ScentKind kind, double storageFactor, double maskingFactor,
        double windMultiplier, double strength = 1)
    {
        if (!double.IsFinite(storageFactor) || !double.IsFinite(maskingFactor)
            || !double.IsFinite(windMultiplier) || !double.IsFinite(strength)) return 0;
        return BaseRange(kind) * Math.Clamp(storageFactor, 0, 1) * Math.Clamp(maskingFactor, 0, 1)
            * Math.Clamp(windMultiplier, .5, 1.5) * Math.Clamp(strength, 0, 4);
    }

    public static double QuantityFactor(int stackSize, double weight = 1, double decay = 0, double temperature = 20)
    {
        if (!double.IsFinite(weight) || weight <= 0) weight = 1;
        if (!double.IsFinite(decay)) decay = 0;
        if (!double.IsFinite(temperature)) temperature = 20;
        var extra = Math.Max(1, stackSize) - 1d;
        var quantity = 1 + .4 * extra / (extra + 7);
        var mass = Math.Clamp(Math.Pow(weight, .15), .7, 1.3);
        var heat = Math.Clamp(1 + (temperature - 20) * .012, .55, 1.25);
        return Math.Clamp(quantity * mass * (1 + .45 * Math.Clamp(decay, 0, 1)) * heat, .35, 2);
    }

    public static double TrailLifetimeGameHours(double rain, bool snow)
    {
        var lifetime = DefaultTrailLifeGameHours;
        if (snow) lifetime *= 2;
        else if (double.IsFinite(rain) && rain > .1) lifetime /= 4;
        return lifetime;
    }

    // A weather change scales only the unspent fraction of the trail.
    public static double RemainingLife(double remaining, double previousLife, double newLife)
        => previousLife > 0 ? Math.Clamp(remaining / previousLife, 0, 1) * newLife : 0;

    public static double FuelRepellentMultiplier(string? code)
    {
        if (code is null) return 1;
        var path = code[(code.IndexOf(':') + 1)..];
        if (path.Contains("peat", StringComparison.OrdinalIgnoreCase)) return 1.4;
        if (path.Contains("coal", StringComparison.OrdinalIgnoreCase) && !path.Contains("charcoal", StringComparison.OrdinalIgnoreCase)) return 1.3;
        if (path.Contains("charcoal", StringComparison.OrdinalIgnoreCase)) return .7;
        return 1;
    }

    public static bool CooldownReady(double nowSeconds, double lastTriggeredSeconds, double cooldownSeconds)
        => double.IsFinite(nowSeconds) && double.IsFinite(cooldownSeconds) && cooldownSeconds >= 0
            && (!double.IsFinite(lastTriggeredSeconds) || nowSeconds - lastTriggeredSeconds >= cooldownSeconds);
}
