using FtdMcp.Core;

namespace FtdMcp.Mod;

// FtD links a live ship to its saved design by name only. Remember which ships came from a preset or a
// live copy, so a save never replaces an unrelated design that happens to share the name.
internal sealed partial class FleetDirectory
{
    private readonly Dictionary<MainConstruct,(int version,DateTime since)> unsaved = new();
    // A hosted game queues spawns and creates the ships in later frames.
    private readonly List<(string name,DateTime at)> expected = new();
    private readonly Dictionary<string,(MainConstruct ship,DateTime stamp)> writers = new(StringComparer.OrdinalIgnoreCase);

    internal void Expect(ShipDraft draft)
    {
        // A file and a new ship can share a name in one group. Their arrival order is unknown, so expect both.
        var names = new HashSet<string>(draft.Members.Where(m => !m.FromFile).Select(m => m.Design.Name));
        foreach (var m in draft.Members.Where(m => names.Contains(m.Design.Name))) expected.Add((m.Design.Name,DateTime.UtcNow));
    }

    // Look for requested ships about once a second, so none goes unnoticed until a later tool call.
    // Give up on spawns that the host never delivered.
    private DateTime nextArrival;
    private void WatchArrivals()
    {
        if (expected.Count == 0 || DateTime.UtcNow < nextArrival) return;
        nextArrival = DateTime.UtcNow.AddSeconds(1);
        Refresh();
        expected.RemoveAll(e => DateTime.UtcNow-e.at > TimeSpan.FromMinutes(5));
    }

    private void Arrived(MainConstruct ship)
    {
        int i = expected.FindIndex(e => e.name == ship.GetBlueprintName());
        if (i < 0 || unsaved.ContainsKey(ship)) return;
        unsaved[ship] = (ship.GetBlueprintVersion(),expected[i].at);
        expected.RemoveAt(i);
    }

    // The player can also save in the game. That raises the version of a changed ship. For an unchanged
    // one, look for a file of the same name and version written since the ship was requested. With two live
    // ships of that name the file could belong to either, so it proves nothing.
    private bool NeverSaved(MainConstruct ship,IEnumerable<(string path,int version)> namesakes)
    {
        if (!unsaved.TryGetValue(ship,out var origin)) return false;
        Refresh(); // See every live ship before deciding whose file it is.
        int version = ship.GetBlueprintVersion();
        bool alone = !ids.Keys.Any(c => !ReferenceEquals(c,ship) &&
            string.Equals(c.GetBlueprintName(),ship.GetBlueprintName(),StringComparison.OrdinalIgnoreCase));
        bool saved = version != origin.version || alone && namesakes.Any(f =>
        {
            var stamp = File.GetLastWriteTimeUtc(f.path);
            return f.version == version && stamp > origin.since &&
                !(writers.TryGetValue(f.path,out var writer) && writer.stamp == stamp && !ReferenceEquals(writer.ship,ship));
        });
        if (saved) unsaved.Remove(ship);
        return !saved;
    }

    // Names a new ship should avoid.
    public IEnumerable<string> UsedNames()
    {
        Refresh();
        var names = ids.Keys.Select(c => Label(c.GetBlueprintName())).ToList();
        try { names.AddRange(Library().Select(f => f.Name)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Only a naming hint.
        return names;
    }
}
