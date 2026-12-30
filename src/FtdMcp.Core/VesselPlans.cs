namespace FtdMcp.Core;

// A recipe describes a candidate. The normal edit path still validates and acknowledges every step.
public static class VesselPlans
{
    public static readonly Guid Pad = new("6c0bab88-aa88-4825-9cf5-55df36aa12b8");

    public static HashSet<string> Sections(string? query)
    {
        var sections=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (query??"").Split(new[]{',',' ','\t'},StringSplitOptions.RemoveEmptyEntries))
        {
            string name=part.ToLowerInvariant();
            if (name is not ("all" or "summary" or "ai" or "weapons" or "children" or "power" or
                "propulsion" or "helms" or "resources" or "trial"))
                throw new ArgumentException("Choose all, summary, ai, weapons, children, power, propulsion, helms, resources or trial.");
            sections.Add(name);
        }
        if (sections.Count==0) sections.Add("all");
        return sections;
    }
    public static readonly Guid Twin = new("268d79bf-c266-48ed-b01b-76c8d4d31c92");
    public static readonly Guid Turret = new("9d4fa368-3e44-4262-a213-4157a14d3677");
    public static readonly Guid Assault = new("742f063f-d0fe-4f41-8717-a2c75c38d5e0");
    public static readonly Guid Ammo = new("31277649-04ec-45db-adfc-4a7d0a73686a");
    public static readonly Guid Lead = new("e71e6f97-fbe8-4bf5-9645-d15179ba0c17");
    public static readonly Guid Mainframe = new("26a604f0-071c-49ca-8a0e-e1d9c959b1c5");
    public static readonly Guid LocalController = new("f1070c58-4f5d-40c2-b5ed-8c08673d71a5");
    private static readonly Guid Radar = new("10a165d1-1333-4c57-a942-b857542c4b45");
    private static readonly Guid Processor = new("3ed4d2a4-62ce-4807-b516-6da685804e1e");
    private static readonly Guid Transmitter = new("a56e0dcf-94e4-48a0-b8b9-5e33e0ab69cf");

    public static int[] Cell(int[]? p)
    {
        if (p == null || p.Length != 3 || p.Any(n => n < -8192 || n > 8192))
            throw new ArgumentException("Supply a local [x,y,z] cell within ±8192 m.");
        return p;
    }

    public static int Volume(int[] min, int[] max)
    {
        Cell(min);
        Cell(max);
        long count = 1;
        for (int i = 0; i < 3; i++)
        {
            if (min[i] > max[i]) throw new ArgumentException("Minimum must not exceed maximum on any axis.");
            count *= max[i] - min[i] + 1;
        }
        if (count > 8192) throw new ArgumentException("Inspect up to 8192 cells per request. Split larger boxes.");
        return (int)count;
    }

    // The hull also uses rubber below deck. Sort by the exposed working surface
    // and centerline before sampling so side plating cannot crowd out an aft pad.
    public static IEnumerable<(int x,int y,int z)> PadCandidates(
        IEnumerable<(int x,int y,int z)> cells,int middle) =>
        cells.OrderByDescending(c=>c.y).ThenBy(c=>Math.Abs(c.x-middle)).ThenByDescending(c=>c.z).Take(64);

    public static EditOp Place(string key, Guid item, int[] p, int rotation = 0, string? after = null, string grid = "main") =>
        new()
        {
            Key = key, Block = item.ToString(), Cell = (int[])Cell(p).Clone(), Grid = grid,
            Rotation = rotation, Facing = rotation == 2 ? "aft" : rotation == 4 ? "down" : "forward",
            DependsOn = after == null ? Array.Empty<string>() : new[] { after }
        };

    public static EditOp[] Gun(int[] p, bool aft, bool assembled)
    {
        if (!assembled) return new[] { Place("twin-aa", Twin, p, aft ? 2 : 0) };
        var root = Place("turret",Turret,p,aft ? 2 : 0);
        return new[] { root, Place("gun",Assault,new[] { 0,1,0 },0,root.Key,"@" + root.Key) };
    }

    public static EditOp[] Engine(int[] p)
    {
        Cell(p);
        int[] Offset(int y, int z) => new[] { p[0],p[1] + y,p[2] + z };
        // As on the starter machinery deck, BLR 4 places the cylinder's local down toward -Z.
        return new[]
        {
            Place("generator",Outfit.Generator,p),
            Place("tank",Outfit.Fuel,Offset(0,-1),0,"generator"),
            Place("cylinder",Outfit.Cylinder,Offset(0,1),4,"generator"),
            Place("injector",Outfit.Injector,Offset(1,1),2,"cylinder"),
            Place("radiator",Outfit.Radiator,Offset(0,2),0,"cylinder"),
            Place("cooling",Outfit.Radiator,Offset(1,2),0,"radiator")
        };
    }

    public static EditOp[] RadarMast(int[] p)
    {
        Cell(p);
        int[] Offset(int y,int z) => new[] { p[0],p[1]+y,p[2]+z };
        return new[]
        {
            Place("mainframe",Mainframe,p),
            Place("processing",Processor,Offset(0,-1),0,"mainframe"),
            new EditOp { Key="radio", Block=Transmitter.ToString(), Grid="main", Cell=Offset(0,1),
                Orientation="connector", AttachTo=Offset(0,0), DependsOn=new[]{"mainframe"} },
            Place("radar",Radar,Offset(1,0),0,"mainframe")
        };
    }

    // FtD's twin AA occupies 3x3x2. Its rotating shield and elevated barrels reach beyond it.
    public static bool ClearSweep(int[] p, Func<int,int,int,bool> free, int radius = 2, int height = 4)
    {
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        for (int y = 0; y < height; y++)
            if (!free(p[0]+x,p[1]+y,p[2]+z)) return false;
        return true;
    }
}
