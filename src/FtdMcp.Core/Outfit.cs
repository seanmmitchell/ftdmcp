namespace FtdMcp.Core;

/// <summary>Fit the player's copy. The bare hull definitions remain independent of the equipment layout.</summary>
public static class Outfit
{
    public static readonly Guid Hatch = new("83e3a5e9-cfb8-4a0c-9ced-6f53822cd2f1");
    public static readonly Guid Ladder = new("6c2979f0-365a-4e9c-88ee-7b9d931409cb");
    public static readonly Guid Controller = new("c6b9d38c-01e5-4a37-8493-2b7f7f1d74fb");
    public static readonly Guid Chair = new("0706d2b0-c244-4e0f-8577-79338cb073cf");
    public static readonly Guid Generator = new("4c24445d-a29b-446e-b03f-29e570e9d47d");
    public static readonly Guid Cylinder = new("515ee20d-20d8-4195-bea5-213e6f1fd929");
    public static readonly Guid Injector = new("f94702c9-cb55-49e3-8cc4-138288fa1f13");
    public static readonly Guid Radiator = new("da59d582-9254-4091-988e-b670dcabe84a");
    public static readonly Guid Fuel = new("5d8870cd-d401-4b52-a3dc-641c02b3b31f");
    private static readonly Guid Glass = new("2d519ca8-1f12-4a8e-9340-aa6648b5e799");
    private static readonly Guid Pump = new("8331c71c-5725-472d-ad2e-65e4110982b7");
    private static readonly Guid Alloy = Deck.Materials["alloy"];

    public static List<FleetBlock> Build(FleetDesign d)
    {
        var baseline = FleetBuilder.Blocks(d);
        // Replace only the solid lower bridge in the working copy. Keep the stepped crown.
        var blocks = baseline.Where(b => b.Y <= 0 || b.Y > 3).ToList();
        var occupied = new HashSet<(int x, int y, int z)>();
        foreach (var b in blocks)
            for (int i = 0; i < b.Length; i++) occupied.Add((b.X, b.Y, b.Z + i));

        void Add(int x, int y, int z, Guid item, int rotation = 0)
        {
            if (!occupied.Add((x,y,z))) throw new ArgumentException($"Equipment overlap at ({x}, {y}, {z}).");
            blocks.Add(new FleetBlock(x, y, z, 1, item, rotation));
        }
        int aft = d.Bridge - d.BridgeLength / 2;
        int fore = d.Bridge + d.BridgeLength / 2 - 1;
        int width = d.BridgeWidth / 2;
        // The open aft door, centre aisle and exterior walkways all have two metres of headroom.
        for (int z = aft; z <= fore; z++)
        {
            for (int x = -width; x <= width; x++)
            {
                if (Math.Abs(x) == width || z == fore || (z == aft && Math.Abs(x) > 1))
                {
                    Add(x, 1, z, Alloy);
                    Add(x, 2, z, z == aft || (Math.Abs(x) == width && z == fore) ? Alloy : Glass);
                }
                Add(x, 3, z, Alloy);
            }
        }
        Add(0, 1, fore - 2, Chair);
        Add(0, 1, fore - 1, Controller);

        var (hatch, floor, spacing) = FindRoom(d, occupied, aft, fore);
        // Keep the pump beside the walkway if its original location would be covered by the floor.
        var pump = blocks.Single(b => b.Item == Pump);
        if (pump.Y == floor && pump.Z >= hatch - 6 && pump.Z <= hatch + 1)
        {
            int dest = Enumerable.Range(2, d.Length - 4).OrderBy(z => Math.Abs(z - pump.Z)).FirstOrDefault(z =>
                (z < hatch - 6 || z > hatch + 1) && occupied.Contains((0,pump.Y - 1,z))
                && !occupied.Contains((0,pump.Y,z)) && !occupied.Contains((0,pump.Y + 1,z)));
            if (dest == 0) throw new ArgumentException("No free pump position beside the machinery space.");
            blocks.Remove(pump);
            occupied.Remove((0,pump.Y,pump.Z));
            Add(0,pump.Y,dest,Pump);
        }

        // A hatch replaces one cell of a longitudinal structural beam. Preserve the beam's other cells.
        var plank = blocks.Single(b => b.X == 0 && b.Y == 0 && b.Z <= hatch && b.Z + b.Length > hatch);
        blocks.Remove(plank);
        var deckMaterial = d.IsSubmarine ? d.Material : d.Style == "fast" ? "alloy" : "wood";
        for (int i = 0; i < plank.Length; i++)
        {
            int z = plank.Z + i;
            occupied.Remove((0,0,z));
            if (z != hatch) Add(0,0,z,Deck.Materials[deckMaterial]);
        }
        Add(0, 0, hatch, Hatch, 8);
        for (int z = hatch - 6; z <= hatch + 1; z++)
        for (int x = -spacing; x <= spacing; x++)
            if (!occupied.Contains((x,floor,z))) Add(x,floor,z,Alloy);

        for (int y = floor + 1; y < 0; y++)
        {
            Add(0,y,hatch,Ladder);
            if (!occupied.Contains((0,y,hatch + 1))) Add(0,y,hatch + 1,Alloy);
        }
        // Two direct-drive generator modules flank a continuous inspection aisle. The cylinder's
        // local down faces the generator (-Z). Fuel storage supplies materials to the whole ship.
        foreach (int x in new[] { -spacing, spacing })
        {
            int y = floor + 1, z = hatch - 4;
            Add(x,y,z - 1,Fuel);
            Add(x,y,z,Generator);
            Add(x,y,z + 1,Cylinder,4);
            Add(x,y + 1,z + 1,Injector,2);
            Add(x,y,z + 2,Radiator);
            Add(x,y + 1,z + 2,Radiator);
        }
        blocks.AddRange(Propulsion.Blocks(d, blocks).ToArray());
        Fairing.Add(d, baseline, blocks);
        return blocks;
    }

    private static (int hatch, int floor, int spacing) FindRoom(FleetDesign d,
        HashSet<(int x, int y, int z)> occupied, int aft, int fore)
    {
        // Prefer the bay just ahead of the bridge, never punch a hole through a reserved mounting pad.
        foreach (int hatch in Enumerable.Range(7,d.Length - 10).OrderBy(z => Math.Abs(z - fore - 2)))
        {
            if ((hatch >= aft && hatch <= fore) || !occupied.Contains((0,0,hatch)) ||
                d.Mounts.Any(p => Math.Abs(p.Z - hatch) <= p.Diameter / 2)) continue;
            for (int floor = 1 - d.Depth; floor <= -3; floor++)
            for (int spacing = d.Beam >= 13 ? 2 : 1; spacing >= 1; spacing--)
            {
                bool clear = true;
                for (int z = hatch - 6; z <= hatch && clear; z++)
                for (int y = floor + 1; y <= -1 && clear; y++)
                for (int x = -spacing; x <= spacing; x++)
                    if (occupied.Contains((x,y,z))) { clear = false; break; }
                if (clear) return (hatch,floor,spacing);
            }
        }
        throw new ArgumentException("No walkable engine bay fits here. Increase the beam or length.");
    }
}
