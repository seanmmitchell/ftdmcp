namespace FtdMcp.Core;

public sealed class SavedDesign
{
    public string Name { get; set; } = "";
    public int Version { get; set; }
}

// FtD matches a live ship to its blueprint by name alone. Check that the file really is an earlier
// revision of this ship before saving over it.
public static class SaveRules
{
    /// <summary>Index of the saved design to save over, or -1 to create a file with the returned name.</summary>
    /// <param name="requested">Null saves the current design. Any name asks for a separate new file.</param>
    /// <param name="unsaved">True for a new ship from a preset or a live copy that has never been saved.</param>
    public static (string Name,int Over) Choose(string? requested,string current,int version,bool unsaved,
        IReadOnlyList<SavedDesign> library)
    {
        bool Same(SavedDesign d,string name) => string.Equals(d.Name,name,StringComparison.OrdinalIgnoreCase);
        if (requested!=null)
        {
            requested=CombatRules.BlueprintName(requested);
            if (library.Any(d=>Same(d,requested)))
                throw new ArgumentException("That blueprint already exists. Omit name to save over this ship's own design, or choose a fresh name for a separate copy.");
            return (requested,-1);
        }
        var found=Enumerable.Range(0,library.Count).Where(i=>Same(library[i],current)).ToArray();
        if (found.Length==0) return (CombatRules.BlueprintName(current),-1);
        if (found.Length>1)
            throw new ArgumentException($"Several saved designs are named {current}. Save over the right one in the game, or supply a fresh name.");
        var saved=library[found[0]];
        if (unsaved)
            throw new ArgumentException($"This new ship has not been saved, and {current} is already a different saved design. Supply a fresh name.");
        if (saved.Version>version)
            throw new ArgumentException($"The saved {current} is version {saved.Version}, newer than this ship's version {version}. Load the newer design, or supply a fresh name.");
        return (saved.Name,found[0]);
    }
}
