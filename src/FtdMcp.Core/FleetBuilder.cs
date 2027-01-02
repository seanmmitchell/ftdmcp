namespace FtdMcp.Core;

/// <summary>Builds a closed shell, a clear working deck and a stepped bridge from a station profile.</summary>
public static class FleetBuilder
{
    private enum Cell : byte { Empty, Alloy, Metal, Wood, Glass, Rubber, Pump, Lead }

    private static readonly Guid[,] Items = NativeItems();

    private static Guid[,] NativeItems()
    {
        var ids = new Guid[(int)Cell.Lead + 1, 5];
        foreach (var material in new[] { Cell.Alloy, Cell.Metal, Cell.Wood })
            for (int length = 1; length <= 4; length++)
                ids[(int)material, length] = new Deck(length, 1, material.ToString().ToLowerInvariant()).Blocks().Single().Item;
        ids[(int)Cell.Glass, 1] = new Guid("2d519ca8-1f12-4a8e-9340-aa6648b5e799");
        ids[(int)Cell.Rubber, 1] = new Guid("6c0bab88-aa88-4825-9cf5-55df36aa12b8");
        ids[(int)Cell.Pump, 1] = new Guid("8331c71c-5725-472d-ad2e-65e4110982b7");
        ids[(int)Cell.Lead, 1] = new Guid("e71e6f97-fbe8-4bf5-9645-d15179ba0c17");
        ids[(int)Cell.Lead, 2] = new Guid("d5e50322-fbc0-4e09-bfab-050f431146a9");
        ids[(int)Cell.Lead, 3] = new Guid("19ee2ba3-9443-4a44-97fd-bad9b1443895");
        ids[(int)Cell.Lead, 4] = new Guid("f5d2db25-114e-473a-8313-96831ccd011e");
        return ids;
    }

    public static List<FleetBlock> Blocks(FleetDesign design)
    {
        Validate(design);
        var hull = new Hull(design);
        hull.Shell();
        hull.Pads();
        hull.Bridge();
        return hull.Pack();
    }

    // Interpolate the 11 design stations before rounding. Fractional station indices matter near the bow.
    private static double StationFraction(FleetDesign d, int z)
    {
        var station = 10.0 * z / (d.Length - 1);
        var i = Math.Min(9, (int)station);
        var fraction = d.Widths[i] + (station - i) * (d.Widths[i + 1] - d.Widths[i]);
        // A single full-beam station can fall between two cells. Preserve its width on the nearest row.
        int nearest = (int)Math.Round(station);
        if (nearest is > 0 and < 10 && d.Widths[nearest] == 1 && d.Widths[nearest - 1] < 1 &&
            d.Widths[nearest + 1] < 1 && Math.Round(nearest * (d.Length - 1) / 10.0) == z) return 1;
        return fraction;
    }

    private static int HalfWidth(FleetDesign d, int z)
    {
        double fraction = StationFraction(d, z);
        return d.IsSubmarine ? SubmarineHalfWidth(d, fraction, 0) : (int)Math.Floor((d.Beam / 2) * fraction + 1e-8);
    }

    // Elliptical sections taper vertically as well as horizontally at both ends.
    // Clip the ellipse at 84% of its height to leave a flat deck and keel.
    private static int SubmarineHalfWidth(FleetDesign d, double fraction, int h)
    {
        int mid = d.Depth / 2;
        double y = .84 * (mid - Math.Min(h, d.Depth - h)) / mid;
        double square = fraction * fraction - y * y;
        return square < 0 ? -1 : (int)Math.Round((d.Beam / 2) * Math.Sqrt(square));
    }

    private static void CheckSize(int length, int beam)
    {
        if (length is < 25 or > 240 || beam is < 7 or > 51 || beam % 2 == 0)
            throw new ArgumentException("Choose a length of 25–240 m and an odd beam of 7–51 m.");
    }

    public static void Validate(FleetDesign d)
    {
        if (d == null) throw new ArgumentNullException(nameof(d));
        CheckSize(d.Length, d.Beam);
        if (d.Style is not ("sleek" or "armored" or "fast") || d.Material is not ("alloy" or "metal" or "wood"))
            throw new ArgumentException("Unsupported hull style or material.");
        if (d.Widths == null || d.Widths.Length != 11 || d.Widths.Any(w => !(w >= 0 && w <= 1)))
            throw new ArgumentException("Provide eleven fractional half-beam stations.");
        if (d.Depth is < 4 or > 20 || d.BridgeHeight is < 2 or > 12 ||
            d.BridgeLength < 4 || d.BridgeLength > d.Length || d.BridgeLength % 2 != 0 ||
            d.BridgeWidth < 3 || d.BridgeWidth > d.Beam || d.BridgeWidth % 2 == 0 ||
            d.Mounts == null || d.Mounts.Length > 12)
            throw new ArgumentException("Invalid hull depth, bridge dimensions or pad count.");
        var reserved = new bool[d.Length];
        void Reserve(int center, int length, int width)
        {
            if (center < length / 2 || center > d.Length - (length + 1) / 2)
                throw new ArgumentException("A pad or bridge extends past the ends of the ship.");
            for (var z = center - length / 2; z < center + (length + 1) / 2; z++)
            {
                if (reserved[z] || HalfWidth(d, z) < width / 2)
                    throw new ArgumentException("Overlapping or overhanging deck fittings. Increase the length or beam.");
                reserved[z] = true;
            }
        }
        Reserve(d.Bridge, d.BridgeLength, d.BridgeWidth);
        foreach (var pad in d.Mounts)
        {
            if (pad == null || pad.Diameter < 3 || pad.Diameter > d.Beam || pad.Diameter % 2 != 1)
                throw new ArgumentException("Use odd pad diameters of at least 3 m.");
            Reserve(pad.Z, pad.Diameter, pad.Diameter);
        }
    }

    /// <summary>Return a resized copy. Keep the station profile and the original design intact.</summary>
    public static FleetDesign Resize(FleetDesign design, int length, int beam)
    {
        Validate(design);
        CheckSize(length, beam);
        double dz = (double)(length - 1) / (design.Length - 1);
        double dx = (double)(beam - 1) / (design.Beam - 1);
        int Scale(int value, double scale) => (int)Math.Round(value * scale, MidpointRounding.AwayFromZero);
        int Odd(int value, double scale) => 1 + 2 * Math.Max(1, Scale(value / 2, scale));
        var result = new FleetDesign
        {
            Id = design.Id, Name = design.Name, Style = design.Style, Class = design.Class,
            Notes = design.Notes, Role = design.Role, Material = design.Material,
            Length = length, Beam = beam, Widths = design.Widths.ToArray(),
            Depth = Math.Max(4, Math.Min(20, Scale(design.Depth, Math.Sqrt(dx)))),
            Bridge = Scale(design.Bridge, dz),
            BridgeWidth = Math.Min(beam - 2, Odd(design.BridgeWidth, dx)),
            BridgeLength = 2 * Math.Max(2, Scale(design.BridgeLength / 2, dz)),
            BridgeHeight = design.BridgeHeight,
            Mounts = design.Mounts.Select(p => new FleetMount
            {
                Z = Scale(p.Z, dz), Diameter = Odd(p.Diameter, Math.Min(dx, dz))
            }).ToArray()
        };
        Validate(result);
        // Leave one deck cell beside each wall, including the turns at the ends of the bridge.
        // The local beam can be smaller than the ship's nominal beam on tapered hulls.
        int first = Math.Max(0, result.Bridge - result.BridgeLength / 2 - 1);
        int last = Math.Min(length - 1, result.Bridge + result.BridgeLength / 2);
        for (int z = first; z <= last; z++)
            result.BridgeWidth = Math.Min(result.BridgeWidth, Math.Max(3, 2 * HalfWidth(result, z) - 1));
        return result;
    }

    private sealed class Hull(FleetDesign d)
    {
        private readonly int half = d.Beam / 2;
        private readonly Cell[,,] cells = new Cell[d.Beam, d.Depth + d.BridgeHeight + d.Depth / 2 + 1, d.Length];
        private readonly Cell plating = d.Material switch { "metal" => Cell.Metal, "wood" => Cell.Wood, _ => Cell.Alloy };
        private bool Armored => d.Style == "armored";
        private bool Fast => d.Style == "fast";

        private void Set(int x, int y, int z, Cell material) => cells[x + half, y + d.Depth, z] = material;

        public void Shell()
        {
            var spans = new int[d.Depth + 1, d.Length];
            for (int z = 0; z < d.Length; z++)
            {
                if (d.IsSubmarine)
                {
                    double fraction = StationFraction(d, z);
                    for (int h = 0; h <= d.Depth; h++)
                        spans[h,z] = SubmarineHalfWidth(d, fraction, h);
                    continue;
                }
                int radius = HalfWidth(d, z);
                for (int h = 0; h <= d.Depth; h++)
                {
                    double t = (double)h / d.Depth;
                    int stern = (int)(t * d.Depth * (Fast ? .25 : .6));
                    int prow = (int)(t * d.Depth * (Armored ? .9 : 1.6));
                    // Fuller sections on the armored variants, deep V on the fast hulls.
                    double taper = Armored ? .46 * t * t * t : Fast ? .79 * t * t : .68 * t * t;
                    spans[h,z] = z < stern || z + prow >= d.Length
                        ? -1 : (int)Math.Round(radius * (1 - taper));
                }
            }

            for (int z = 0; z < d.Length; z++)
            {
                int edge = spans[0,z];
                for (int x = -edge; x <= edge; x++)
                {
                    int lane = edge - Math.Abs(x);
                    var deck = d.IsSubmarine || lane <= 1 ? plating : Cell.Wood;
                    if (Fast && Math.Abs(x) == 1 && lane > 1) deck = Cell.Alloy;
                    Set(x, 0, z, deck);
                }
                for (int h = 1; h <= d.Depth; h++)
                {
                    int width = spans[h,z];
                    if (width < 0) continue;
                    // Overlap the neighbouring stations and layers, including the upper
                    // shoulder where a submarine's hull can be wider than its deck.
                    int inner = h == d.Depth || z == 0 || z + 1 == d.Length ? 0 :
                        Math.Max(0, Math.Min(Math.Min(width, spans[h+1,z]), Math.Min(spans[h,z-1], spans[h,z+1])));
                    if (d.IsSubmarine) inner = Math.Min(inner, Math.Max(0, spans[h-1,z]));
                    for (int x = inner; x <= width; x++)
                    {
                        // Keep ballast in the bottom plating so the pump still has one open compartment.
                        // The smallest shells have less reserve displacement and use only a metal sole.
                        var material = h == d.Depth && x == 0 && d.Depth >= 7 ? Cell.Lead
                            : h == d.Depth || (!Armored && d.Depth >= 5 && h == d.Depth - 1) ? Cell.Metal
                            : d.IsSubmarine ? plating
                            : h == 1 ? Cell.Rubber
                            : h > d.Depth / 2 ? Cell.Alloy : plating;
                        Set(x, -h, z, material);
                        Set(-x, -h, z, material);
                    }
                }
            }
            // A pump attaches downward. Keep it on the flat bottom of the sealed main compartment.
            int mid = d.Length / 2;
            if (cells[half, 1, mid] != Cell.Empty || cells[half, 0, mid] == Cell.Empty)
                throw new ArgumentException("No interior clearance for the air pump.");
            Set(0, 1 - d.Depth, mid, Cell.Pump);
        }

        public void Pads()
        {
            foreach (var mount in d.Mounts)
            {
                int r = mount.Diameter / 2;
                for (int z = -r; z <= r; z++)
                for (int x = -r; x <= r; x++)
                {
                    int distance = x*x + z*z;
                    if (distance > r*r + r) continue;
                    var finish = distance == 0 ? Cell.Rubber
                        : distance > r*r - r ? Cell.Alloy : Cell.Metal;
                    Set(x, 0, mount.Z + z, finish);
                }
            }
        }

        public void Bridge()
        {
            int h = d.BridgeHeight;
            for (int y = 1; y <= h; y++)
            {
                int step = Armored ? (y - 1) / 3 : y / 2;
                int width = Math.Max(1, d.BridgeWidth / 2 - step);
                int aft = d.Bridge - d.BridgeLength / 2 + Math.Min(d.BridgeLength / 2 - 2, step);
                int fore = d.Bridge + d.BridgeLength / 2 - 1 - Math.Min(d.BridgeLength / 2 - 2, Fast ? 2 * step : step);
                for (int z = aft; z <= fore; z++)
                {
                    int corner = Math.Min(z - aft, fore - z);
                    int cut = Math.Max(0, (Armored ? 1 : Math.Max(1, width / 2)) - corner);
                    int edge = Math.Max(1, width - cut);
                    for (int x = -edge; x <= edge; x++)
                    {
                        bool wall = Math.Abs(x) == edge || corner == 0;
                        var finish = y == h - 1 && wall && z != aft ? Cell.Glass
                            : y == h && Fast && Math.Abs(x) == 1 ? Cell.Rubber
                            : y == 1 && Armored && wall ? Cell.Metal : Cell.Alloy;
                        Set(x, y, z, finish);
                    }
                }
            }
            int top = h + (d.IsSubmarine ? 2 : d.Depth / 2);
            for (int y = h + 1; y <= top; y++) Set(0, y, d.Bridge, Cell.Metal);
            if (d.IsSubmarine) return;
            int arm = Armored ? 2 : 1;
            for (int x = -arm; x <= arm; x++) Set(x, top - 1, d.Bridge, Cell.Alloy);
        }

        public List<FleetBlock> Pack()
        {
            var blocks = new List<FleetBlock>();
            for (int y = 0; y < cells.GetLength(1); y++)
            for (int x = 0; x < d.Beam; x++)
            for (int z = 0; z < d.Length;)
            {
                Cell kind = cells[x,y,z];
                if (kind == Cell.Empty) { z++; continue; }
                int size = 1;
                if (kind is Cell.Wood or Cell.Alloy or Cell.Metal or Cell.Lead)
                    while (size < 4 && z + size < d.Length && cells[x,y,z+size] == kind) size++;
                blocks.Add(new FleetBlock(x - half, y - d.Depth, z, size, Items[(int)kind,size]));
                z += size;
            }
            return blocks;
        }
    }
}
