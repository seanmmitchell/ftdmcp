namespace FtdMcp.Core;

// Keep the brief on each draft in the game so voice, MCP and typed revisions share the same checks.
public sealed class ShipRequirements
{
    public int? FixedLength { get; set; }
    public int? FixedBeam { get; set; }
    public int? MinPadDiameter { get; set; }
    public int? MaxPumps { get; set; }
    public static readonly Guid Pump = new("8331c71c-5725-472d-ad2e-65e4110982b7");

    internal ShipRequirements Copy() => (ShipRequirements)MemberwiseClone();

    public bool SameAs(ShipRequirements other) => FixedLength == other.FixedLength && FixedBeam == other.FixedBeam &&
        MinPadDiameter == other.MinPadDiameter && MaxPumps == other.MaxPumps;

    public void Check(ShipDraft draft)
    {
        var d = draft.Design;
        if (FixedLength.HasValue && FixedLength != d.Length)
            throw new ArgumentException($"Length is fixed at {FixedLength} m. Keep that length and revise the layout.");
        if (FixedBeam.HasValue && FixedBeam != d.Beam)
            throw new ArgumentException($"Beam is fixed at {FixedBeam} m. Keep that beam and redistribute weight lower in the hull for roll control.");
        if (MinPadDiameter.HasValue && (MinPadDiameter < 1 || d.Mounts.Any(m => m.Diameter < MinPadDiameter)))
            throw new ArgumentException($"Every pad must be at least {MinPadDiameter} m. Try a larger hull within the other limits.");
        if (MaxPumps.HasValue && draft.Blocks.Count(b => b.Item == Pump) > MaxPumps)
            throw new ArgumentException("Each starter uses one air pump. A pump-free layout needs a separate buoyancy test.");
    }
}
