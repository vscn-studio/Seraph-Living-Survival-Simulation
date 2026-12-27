namespace Seraph.Client;

// One shuffle per full rotation. Short rests and waking up do not reset the rotation.
internal sealed class SleepTipDeck(Func<string, bool> enabled)
{
    private readonly string[] keys = AvailableTips(enabled);
    private int cursor;

    internal string Next()
    {
        if (cursor == 0 || cursor == keys.Length)
        {
            var previous = cursor == 0 ? null : keys[^1];
            Random.Shared.Shuffle(keys);
            if (keys.Length > 1 && keys[0] == previous) (keys[0], keys[1]) = (keys[1], keys[0]);
            cursor = 0;
        }
        return keys[cursor++];
    }

    internal static string[] AvailableTips(Func<string, bool> enabled)
    {
        var keys = new List<string>();
        void Add(params string[] names)
        {
            foreach (var name in names) keys.Add("vsslssmod:sleep-tip-" + name);
        }
        Add("fire", "pressure", "water", "rest", "well", "meal", "bedding", "wolves", "wind", "charcoal",
            "pouch", "campwolf", "boar", "wounded", "carcass", "fox", "pig", "cave", "night", "sleepdebt",
            "dodge", "wet", "shade", "mixed", "wait", "budget", "timber", "shelter", "warmth", "chimney",
            "boil", "burn", "stomach", "history", "limp", "latrine", "shovel", "soil", "copperbath", "salt",
            "kiln", "landmark", "prospect", "pot", "grain", "rot", "pit", "anvil");
        if (enabled("herbalinfusions")) Add("teacup", "brew");
        if (enabled("realsmoke")) Add("vent");
        if (enabled("downed")) Add("rescue");
        if (enabled("footprints")) Add("tracks");
        if (enabled("bloodtrail")) Add("trail");
        if (enabled("naturalfertilizer")) Add("slurry");
        if (enabled("cottageindustry")) Add("silo", "haypole", "hay", "haycap");
        if (enabled("soapandlyecontinued")) Add("soap");
        if (enabled("comfybeds")) Add("comfy");
        if (enabled("dead")) Add("remains");
        if (enabled("butchering")) Add("slaughter");
        if (enabled("primitivesurvival")) Add("fishing");
        if (enabled("foodshelves")) Add("shelves");
        if (enabled("torchesheat")) Add("torch");
        if (enabled("carryon")) Add("carry");
        if (enabled("herbalmedicinals")) Add("bandage");
        if (enabled("cartwrightscaravan")) Add("cart");
        if (enabled("potterwheelfork")) Add("potter", "reclaim");
        if (enabled("fieldsofsalt")) Add("saltpond", "evaporate");
        if (enabled("spinningwheel")) Add("spindle", "spin", "loom");
        if (enabled("immersivewoodworking")) Add("trestle", "saw", "tan", "bark");
        if (enabled("bricklayers")) Add("tile");
        if (enabled("vinconomy")) Add("register");

        if (enabled("vssamod"))
        {
            Add("journal", "search", "progress", "journalore", "stick", "grass", "torches", "clay",
                "copper", "seeds", "fruit", "flowers", "forest", "honey", "wax", "valley", "summit",
                "coins", "bones", "handmill");
            if (enabled("vsdirector")) Add("sunset");
            if (enabled("simplevoicechat")) Add("voice");
            if (enabled("seasonalflowers")) Add("season");
            if (enabled("seraphleveling")) Add("quarry");
            if (enabled("realisticwater")) Add("swim");
            if (enabled("footprints")) Add("walking");
            if (enabled("pinyinsearch")) Add("fieldguide");
            if (enabled("tandemwaterwheelfix")) Add("wheel");
        }

        if (enabled("vssttmod"))
        {
            Add("techtree", "links", "oldbuild", "moving", "claim", "visitor", "notification", "branches",
                "knapping", "homestead", "pottery", "bronze", "mill", "steel", "clinic", "gear", "mine",
                "ore", "coal", "lakeice", "berry");
            if (enabled("foodshelves")) Add("farmyard", "coldstore");
            if (enabled("primitivesurvival")) Add("lakeshore");
            if (enabled("cottageindustry")) Add("granary");
            if (enabled("fieldsofsalt")) Add("saltworks");
            if (enabled("stonebakeoven")) Add("stoves");
            if (enabled("herbalinfusions")) Add("teahouse", "distillery");
            if (enabled("gunsofhistory")) Add("armory");
            if (enabled("yangtransport")) Add("rail");
            if (enabled("portcullis")) Add("gate");
            if (enabled("vinconomy")) Add("market");
            if (enabled("vsinstrumentsredux")) Add("music");
        }
        return keys.ToArray();
    }
}
