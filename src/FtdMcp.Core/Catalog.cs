using System.Runtime.Serialization.Json;

namespace FtdMcp.Core;

public static class Catalog
{
    private static readonly Lazy<(FleetDesign[] Designs, string Revision)> Data = new(() =>
    {
        using var source = typeof(Catalog).Assembly.GetManifestResourceStream("fleet.json")
            ?? throw new InvalidOperationException("The starter fleet is missing.");
        var revision = BuildInfo.Hash(source);
        source.Position = 0;
        var designs = (FleetDesign[]?)new DataContractJsonSerializer(typeof(FleetDesign[])).ReadObject(source);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (designs == null || designs.Length == 0) throw new InvalidDataException("Empty starter fleet.");
        foreach (var d in designs)
        {
            if (d == null || string.IsNullOrWhiteSpace(d.Id) || !ids.Add(d.Id))
                throw new InvalidDataException("Invalid or duplicate preset ID.");
            if (string.IsNullOrWhiteSpace(d.Name)) throw new InvalidDataException("Missing preset name.");
            FleetBuilder.Validate(d);
            // Listing also requires a known vessel class, independent of hull geometry.
            _ = Propulsion.PropellerCount(d);
        }
        return (designs, revision);
    });
    internal static (int Count, string Revision) Metadata => (Data.Value.Designs.Length, Data.Value.Revision);
    // Never expose a reference to a baseline, including its profile and individual mounting pads.
    public static IReadOnlyList<FleetDesign> Designs => Data.Value.Designs.Select(d => d.Copy()).ToArray();
    public static FleetDesign Find(string id) => Data.Value.Designs.FirstOrDefault(d => d.Id == id)?.Copy()
        ?? throw new ArgumentException("Unknown preset. Use list_schematics for design IDs, or list_blueprints and preview_fleet with a fileId for a saved vehicle.");
}

public sealed class ShipDraft
{
    public const int DefaultBlockBudget = 200_000;
    public const int DefaultShipBudget = 4;
    public bool OverrideLimits { get; private set; }
    public long TotalBlocks { get; }
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public FleetDesign Design { get; }
    public IReadOnlyList<FleetBlock> Blocks { get; }

    public IReadOnlyList<ShipDraft> Members { get; }
    // Native snapshots never cross the bridge. They stay on the game thread until cancelled or spawned.
    public object? Snapshot { get; }
    public ShipRequirements? Requirements { get; }
    // Loaded from this player's saved blueprint under its own name, so saving continues that design.
    public bool FromFile { get; set; }

    public ShipDraft(FleetDesign dimensions, object snapshot, int blockCount)
    {
        Design = dimensions;
        Blocks = Array.Empty<FleetBlock>();
        Snapshot = snapshot;
        TotalBlocks = blockCount;
        Members = new[] { this };
    }

    public ShipDraft(string designId, int length = 0, int beam = 0, string? name = null, ShipRequirements? requirements = null)
    {
        var source = Catalog.Find(designId);
        Design = length == 0 && beam == 0 ? source : FleetBuilder.Resize(source,
            length == 0 ? source.Length : length, beam == 0 ? source.Beam : beam);
        if (name != null) Design.Name = ShipOrder.ValidateName(name);
        Blocks = Outfit.Build(Design);
        TotalBlocks = Blocks.Count;
        requirements?.Check(this);
        Requirements = requirements;
        Members = new[] { this };
    }

    private ShipDraft(ShipDraft[] members)
    {
        Design = members[0].Design;
        Blocks = members[0].Blocks;
        Members = members;
        TotalBlocks = members.Sum(m => m.TotalBlocks);
    }

    public ShipDraft WithBudget(bool allowLarge)
    {
        if (!allowLarge && TotalBlocks > DefaultBlockBudget)
            throw new ArgumentException("Preview exceeds 200,000 blocks. Reduce the group or explicitly pass override=true.");
        OverrideLimits = allowLarge;
        return this;
    }

    public static ShipDraft Group(ShipOrder[]? orders, Func<ShipOrder,ShipDraft> import, bool allowLarge = false,
        Func<IEnumerable<string>>? used = null)
    {
        if (orders == null || orders.Length == 0 || orders.Any(o => o == null))
            throw new ArgumentException("Choose at least one valid blueprint.");
        if (!allowLarge && orders.Length > DefaultShipBudget)
            throw new ArgumentException("Preview up to four ships or explicitly pass override=true.");
        foreach (var o in orders.Where(o => o.Name != null)) o.Name = ShipOrder.ValidateName(o.Name!);
        var taken = new HashSet<string>(orders.Where(o => o.Name != null).Select(o => o.Name!),StringComparer.OrdinalIgnoreCase);
        if (used != null && orders.Any(o => o.Name == null && o.ShipId == null && o.FileId == null)) taken.UnionWith(used());
        var copies = orders.Select(o =>
        {
            if (o.ShipId == null && o.FileId == null)
            {
                string name = o.Name ?? ShipNames.Suggest(Catalog.Find(o.DesignId),taken);
                taken.Add(name);
                return new ShipDraft(o.DesignId,o.Length,o.Beam,name,o.Requirements);
            }
            if (o.Requirements != null) throw new ArgumentException("Requirements can only be checked on generated presets.");
            if ((o.ShipId != null && o.FileId != null) || !string.IsNullOrEmpty(o.DesignId) || o.Length != 0 || o.Beam != 0)
                throw new ArgumentException("Select exactly one source. Only a preset may be resized.");
            return import(o);
        }).ToArray();
        return (copies.Length == 1 ? copies[0] : new ShipDraft(copies)).WithBudget(allowLarge);
    }

    public ShipDraft Adjust(string change, int member = 0)
    {
        if (Snapshot != null) throw new ArgumentException("A captured blueprint keeps its edits. Edit the new copy in Designer.");
        if (member < 0 || member > Members.Count || (Members.Count > 1 && member == 0))
            throw new ArgumentException("Choose a ship by its 1-based position in the fleet preview.");
        if (Members.Count > 1)
        {
            var updated = Members.ToArray();
            updated[member-1] = updated[member-1].Adjust(change);
            return new ShipDraft(updated).WithBudget(OverrideLimits);
        }
        int length = Design.Length, beam = Design.Beam;
        switch (change)
        {
            case "longer": length += 10; break;
            case "shorter": length -= 10; break;
            case "wider": beam += 2; break;
            case "narrower": beam -= 2; break;
            default: throw new ArgumentException("Choose longer, shorter, wider or narrower.");
        }
        return new ShipDraft(Design.Id, length, beam, Design.Name, Requirements).WithBudget(OverrideLimits);
    }
    public override string ToString() => Snapshot != null ? $"{Design.Name}, blueprint copy, {Design.Length} by {Design.Beam} metres"
        : Members.Count == 1
        ? $"{Design.Name}, {Design.Style} {Design.Class}, {Design.Length} by {Design.Beam} metres, {Blocks.Count} blocks"
        : string.Join(" | ",Members.Select((d,i) => $"{i+1}. {d.Design.Name} {d.Design.Length}x{d.Design.Beam}"));
}
