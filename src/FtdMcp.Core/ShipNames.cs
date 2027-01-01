namespace FtdMcp.Core;

// A preset name labels a baseline in the gallery. A new ship needs its own name, because FtD matches a
// live ship to its saved blueprint by name. The assistant should name ships from the player's request.
// These are for voice, the terminal and callers that leave the name out. They keep each style's theme.
public static class ShipNames
{
    private static readonly Dictionary<string,string[]> Themes = new()
    {
        ["sleek"] = ["Chinook","Levanter","Tramontane","Monsoon","Squall","Khamsin","Ostro","Maelstrom",
            "Pampero","Meltemi","Cyclone","Solano","Simoom","Williwaw","Typhoon","Harmattan"],
        ["armored"] = ["Granite","Gneiss","Garnet","Ironstone","Feldspar","Hematite","Malachite","Porphyry",
            "Gabbro","Dolerite","Quartzite","Corundum","Andesite","Magnetite","Bloodstone","Rhyolite"],
        ["fast"] = ["Kestrel","Goshawk","Petrel","Shearwater","Gannet","Kittiwake","Cormorant","Harrier",
            "Fulmar","Skua","Sandpiper","Avocet","Lapwing","Plover","Curlew","Sparrowhawk"]
    };

    public static bool IsPreset(string name) =>
        Catalog.Designs.Any(d => string.Equals(d.Name,name.Trim(),StringComparison.OrdinalIgnoreCase));

    public static string Suggest(FleetDesign design, IEnumerable<string>? taken = null)
    {
        var used = new HashSet<string>(taken ?? [],StringComparer.OrdinalIgnoreCase);
        var names = Themes[design.Style].Where(n => !used.Contains(n) && !IsPreset(n)).ToArray();
        if (names.Length > 0) return names[(Guid.NewGuid().GetHashCode() & int.MaxValue) % names.Length];
        // A group larger than the list still needs separate names.
        for (int n = 2; ; n++)
            foreach (var name in Themes[design.Style])
                if (!used.Contains($"{name} {n}")) return $"{name} {n}";
    }
}
