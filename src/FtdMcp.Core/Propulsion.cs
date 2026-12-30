namespace FtdMcp.Core;

/// <summary>Stock forward-facing screws and an upright rudder at the foot of the transom.</summary>
public static class Propulsion
{
    public static readonly Guid Propeller = new("3a59c6f8-59dc-4a12-8fd3-c509a9d84906");
    public static readonly Guid Rudder = new("2078227e-d38c-4f58-abd0-6f4878806a9f");

    // FtD 4.4.5 standard propeller, power scale 1. The rudder is passive.
    public const double PowerPerPropeller = 300.0 / 40;

    public static int PropellerCount(FleetDesign d) => d.Class switch
    {
        "corvette" => 2,
        "frigate" => 4,
        "destroyer" => 6,
        "cruiser" => 10,
        "battleship" => 16,
        _ => throw new ArgumentException("Unknown vessel class.")
    };

    public static IEnumerable<FleetBlock> Blocks(FleetDesign d, IReadOnlyList<FleetBlock> hull)
    {
        int pairs = PropellerCount(d) / 2;
        int keel = -d.Depth;
        int halfWidth = (pairs + 1) / 2;
        if (halfWidth > d.Beam / 2)
            throw new ArgumentException("The stern is too narrow for this propulsion layout.");

        // All structural beams extend in +Z. Starting at the aftmost block in either
        // row keeps the full eight metres of required propeller wash clear in -Z.
        int stern = int.MaxValue;
        var supports = new HashSet<(int x, int y)>();
        foreach (var b in hull)
        {
            if (b.Y < keel || b.Y > keel + 1 || Math.Abs(b.X) > halfWidth || b.Z > stern) continue;
            if (b.Z < stern)
            {
                supports.Clear();
                stern = b.Z;
            }
            supports.Add((b.X, b.Y));
        }
        if (supports.Count == 0 || stern > d.Length / 2)
            throw new ArgumentException("No stern plating at keel height for propulsion.");

        // A tapered hull often has a narrower keel than the bank of propellers.
        // Complete its two-row backing plate before fitting any equipment.
        for (int y = keel; y <= keel + 1; y++)
        for (int x = -halfWidth; x <= halfWidth; x++)
            if (!supports.Contains((x, y)))
                yield return new FleetBlock(x, y, stern, 1, Deck.Materials["alloy"]);

        // Native rotation zero faces +Z with +Y up. Both items attach forward.
        // The one rudder occupies its anchor AND the cell below it. Additional
        // rudders do not add turning force. Keep the extra pair in the lower row.
        yield return new FleetBlock(0, keel + 1, stern - 1, 1, Rudder);
        for (int i = 0; i < pairs; i++)
        {
            int x = 1 + i / 2;
            int y = keel + i % 2;
            yield return new FleetBlock(-x, y, stern - 1, 1, Propeller);
            yield return new FleetBlock(x, y, stern - 1, 1, Propeller);
        }
    }
}
