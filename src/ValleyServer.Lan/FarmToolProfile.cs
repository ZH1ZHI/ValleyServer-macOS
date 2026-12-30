using ValleyServer.Standalone;

namespace ValleyServer.Lan;

// A client tool's item ID, displayed name, sprites and level must agree.
// Display names are invariant here, localization is handled by the client.
internal sealed record FarmToolProfile(string Definition, string Type, int Level,
    string ItemId, string Name, int Sprite, int Icon, int WireLength)
{
    private static readonly FarmToolProfile[] Profiles = Create().ToArray();

    private static IEnumerable<FarmToolProfile> Create()
    {
        string[] prefixes = ["", "Copper", "Steel", "Gold", "Iridium"];
        int[] offsets = [0, 7, 14, 42, 49];
        for (int level = 0; level < prefixes.Length; level++)
        {
            string prefix = prefixes[level];
            string adjective = level == 0 ? "" : prefix + " ";
            int extra = prefix.Length + adjective.Length;
            int offset = offsets[level];
            yield return new("tool", "Hoe", level, prefix + "Hoe", adjective + "Hoe",
                21 + offset, 47 + offset, 287 + extra);
            yield return new("pickaxe", "Pickaxe", level, prefix + "Pickaxe", adjective + "Pickaxe",
                105 + offset, 131 + offset, 299 + extra);
            yield return new("axe", "Axe", level, prefix + "Axe", adjective + "Axe",
                189 + offset, 215 + offset, 291 + extra);
            yield return new("watering-can", "WateringCan", level, prefix + "WateringCan", adjective + "Watering Can",
                273 + offset, 296 + offset, 309 + extra);
        }
    }

    public static FarmToolProfile For(ItemStack item) => Profiles.Single(x =>
        x.Definition == item.DefinitionId && x.Level == Math.Min(4, item.Instance?.UpgradeLevel ?? 0));

    public static FarmToolProfile? Identify(string wireType, string id, string name, int length)
    {
        if (wireType is not ("StardewValley.Tools.Hoe" or "StardewValley.Tools.WateringCan" or
            "StardewValley.Tools.Pickaxe" or "StardewValley.Tools.Axe")) return null;
        return Profiles.FirstOrDefault(x => x.ItemId == id && x.Name == name &&
            x.WireLength == length && wireType == "StardewValley.Tools." + x.Type);
    }
}
