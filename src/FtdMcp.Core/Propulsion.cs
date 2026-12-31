namespace FtdMcp.Core;

/// <summary>Stock stern screws, an upright rudder and submarine depth controls.</summary>
public static class Propulsion
{
    public static readonly Guid Propeller = new("3a59c6f8-59dc-4a12-8fd3-c509a9d84906");
    public static readonly Guid Rudder = new("2078227e-d38c-4f58-abd0-6f4878806a9f");

    // FtD 4.4.5 standard propeller, power scale 1. The rudder is passive.
    public const double PowerPerPropeller = 300.0 / 40;

    private static int SternCount(FleetDesign d) => d.Class switch
    {
        "corvette" or "submarine" => 2,
        "frigate" => 4,
        "destroyer" => 6,
        "cruiser" => 10,
        "battleship" => 16,
        _ => throw new ArgumentException("Unknown vessel class.")
    };

    public static int PropellerCount(FleetDesign d) => SternCount(d) + (d.IsSubmarine ? 4 : 0);

    public static IEnumerable<FleetBlock> Blocks(FleetDesign d, IReadOnlyList<FleetBlock> hull)
    {
        int pairs = SternCount(d) / 2;
        int lowerRow = d.IsSubmarine ? -d.Depth / 2 - 1 : -d.Depth;
        int halfWidth = (pairs + 1) / 2;
        if (halfWidth > d.Beam / 2)
            throw new ArgumentException("The stern is too narrow for this propulsion layout.");

        // All structural beams extend in +Z. Starting at the aftmost block in either
        // row keeps the full eight metres of required propeller wash clear in -Z.
        int stern = int.MaxValue;
        var supports = new HashSet<(int x, int y)>();
        foreach (var b in hull)
        {
            if (b.Y < lowerRow || b.Y > lowerRow + 1 || Math.Abs(b.X) > halfWidth || b.Z > stern) continue;
            if (b.Z < stern)
            {
                supports.Clear();
                stern = b.Z;
            }
            supports.Add((b.X, b.Y));
        }
        if (supports.Count == 0 || stern > d.Length / 2)
            throw new ArgumentException("No stern plating at the required height for propulsion.");

        // A tapered hull often has a narrower keel than the bank of propellers.
        // Complete its two-row backing plate before fitting any equipment.
        for (int y = lowerRow; y <= lowerRow + 1; y++)
        for (int x = -halfWidth; x <= halfWidth; x++)
            if (!supports.Contains((x, y)))
                yield return new FleetBlock(x, y, stern, 1, Deck.Materials["alloy"]);

        // Native rotation zero faces +Z with +Y up. Both items attach forward.
        // The one rudder occupies its anchor AND the cell below it. Additional
        // rudders do not add turning force. Keep the extra pair in the lower row.
        yield return new FleetBlock(0, lowerRow + 1, stern - 1, 1, Rudder);
        for (int i = 0; i < pairs; i++)
        {
            int x = 1 + i / 2;
            int y = lowerRow + i % 2;
            yield return new FleetBlock(-x, y, stern - 1, 1, Propeller);
            yield return new FleetBlock(x, y, stern - 1, 1, Propeller);
        }

        if (!d.IsSubmarine) yield break;
        // Put a mirrored pair under each shoulder, clear of the keel. Native
        // rotation 8 attaches to the plating above and leaves the wash below.
        int offset = (d.Length - 1) * 3 / 10;
        foreach (int z in new[] { offset, d.Length - 1 - offset })
        {
            var section = hull.Where(b => b.Y < 0 && b.Z <= z && z < b.Z + b.Length).ToArray();
            int x = section.Max(b => b.X);
            int y = section.Where(b => b.X == x).Min(b => b.Y) - 1;
            if (x < 1 || y < -d.Depth)
                throw new ArgumentException("No clearance for the vertical propellers.");
            yield return new FleetBlock(-x, y, z, 1, Propeller, 8);
            yield return new FleetBlock(x, y, z, 1, Propeller, 8);
        }
    }
}
