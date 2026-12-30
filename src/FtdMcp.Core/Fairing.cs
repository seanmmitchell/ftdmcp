namespace FtdMcp.Core;

/// <summary>Round an equipped copy with mirrored vanilla tapers over the sealed inner shell.</summary>
public static class Fairing
{
    public static Guid Slope(bool metal,int length) => length is >=1 and <=4
        ? (metal ? Metal : Alloy)[length-1] : throw new ArgumentOutOfRangeException(nameof(length));
    private static readonly Guid[] Alloy =
    {
        new("911fe222-f9b2-4892-9cd6-8b154d55b2aa"), new("c6176cb5-0a32-4d68-a749-8ee33b2230c1"),
        new("a3ea61a8-018c-4277-afd9-ac0a34faa759"), new("2a3905ff-2030-421d-a2bf-90fba71c1c5e")
    };
    private static readonly Guid[] Metal =
    {
        new("5548037e-8428-43f8-bcb6-d730dbcd0a79"), new("8477bbec-974c-45bf-a1ce-49a48d5b5307"),
        new("a09be1c6-93fd-4b54-b9ca-62e60efbc818"), new("db9ed060-d556-435b-945c-19c923e233d3")
    };
    public static bool IsMetal(Guid item) => Array.IndexOf(Metal, item) >= 0;
    public static bool IsSlope(Guid item) => IsMetal(item) || Array.IndexOf(Alloy, item) >= 0;

    // FtD 4.4.5 native rotation indices. Local -Z is the full end and -Y the flat backing face.
    public static ((int X,int Y,int Z) Forward, (int X,int Y,int Z) Up) Axes(int rotation) => rotation switch
    {
        16 => ((0,0,1),(1,0,0)), 18 => ((0,0,1),(-1,0,0)),
        17 => ((0,0,-1),(1,0,0)), 19 => ((0,0,-1),(-1,0,0)),
        5 => ((0,-1,0),(1,0,0)), 7 => ((0,-1,0),(-1,0,0)),
        13 => ((1,0,0),(0,-1,0)), 15 => ((-1,0,0),(0,-1,0)),
        12 => ((0,0,1),(0,-1,0)), 14 => ((0,0,-1),(0,-1,0)),
        _ => throw new ArgumentOutOfRangeException(nameof(rotation))
    };

    public static void Add(FleetDesign d, List<FleetBlock> baseline, List<FleetBlock> blocks)
    {
        var plating = d.Material == "metal" ? Metal : Alloy;
        var width = new int[d.Depth+1,d.Length];
        for (int h = 0; h <= d.Depth; h++)
        for (int z = 0; z < d.Length; z++) width[h,z] = -1;

        var skin = new HashSet<(int,int,int)>();
        foreach (var b in baseline)
        {
            if (b.Y > 0) continue;
            for (int i = 0; i < b.Length; i++)
            {
                skin.Add((b.X,b.Y,b.Z+i));
                width[-b.Y,b.Z+i] = Math.Max(width[-b.Y,b.Z+i], Math.Abs(b.X));
            }
        }

        // Work in half sections. A collision on either side rules out both mirrored pieces.
        var taken = new HashSet<(int,int,int)>();
        foreach (var b in blocks)
        {
            foreach (var p in b.Cells()) taken.Add((Math.Abs(p.X),p.Y,p.Z));
            if (b.Item == Propulsion.Propeller || b.Item == Propulsion.Rudder)
                foreach (var p in b.Cells())
                    for (int i = 1; i <= 8; i++)
                        taken.Add(b.Rotation == 8 ? (Math.Abs(p.X),p.Y-i,p.Z) : (Math.Abs(p.X),p.Y,p.Z-i));
        }

        void Fit(int x, int h, int z, int limit, int right, int left)
        {
            var (f,u) = Axes(right);
            int n = 0;
            for (; n < Math.Min(limit,4); n++)
            {
                int px = x + f.X*n, py = -h + f.Y*n, pz = z + f.Z*n;
                if (px < 0 || px > d.Beam/2 || py < -d.Depth || pz < 0 || pz >= d.Length ||
                    taken.Contains((px,py,pz)) || !skin.Contains((px-u.X,py-u.Y,pz-u.Z))) break;
            }
            if (n == 0) return;
            for (int i = 0; i < n; i++) taken.Add((x+f.X*i,-h+f.Y*i,z+f.Z*i));
            blocks.Add(new FleetBlock(x,-h,z,n,plating[n-1],right));
            if (x != 0) blocks.Add(new FleetBlock(-x,-h,z,n,plating[n-1],left));
        }

        // In plan view run the longest available slope from each shoulder toward the narrow end.
        for (int h = 0; h <= d.Depth; h++)
        for (int z = 0; z < d.Length; z++)
        {
            int w = width[h,z];
            if (w < 0 || w >= d.Beam/2) continue;
            if (z > 0 && width[h,z-1] > w) Fit(w+1,h,z,4,16,18);
            if (z+1 < d.Length && width[h,z+1] > w) Fit(w+1,h,z,4,17,19);
        }
        // Fair the rising bow and the underside of the stern, including the centreline.
        for (int h = 1; h <= d.Depth; h++)
        for (int z = 0; z < d.Length; z++)
        {
            if (width[h,z] >= 0 || width[h-1,z] < 0) continue;
            int dir = z < d.Length/2 ? -1 : 1;
            if (z-dir < 0 || z-dir >= d.Length || width[h,z-dir] < 0) continue;
            for (int x = 0; x <= width[h,z-dir]; x++)
                Fit(x,h,z,4,dir > 0 ? 12 : 14,dir > 0 ? 12 : 14);
        }
        // Below the waterline, change from near-vertical sides to a shallow slope at the keel.
        for (int h = 1; h <= d.Depth; h++)
        for (int z = 0; z < d.Length; z++)
        {
            int a = width[h-1,z], b = width[h,z];
            if (b < 0 || a <= b) continue;
            if (a-b > 1) Fit(b+1,h,z,a-b,13,15);
            else Fit(b+1,h,z,4,5,7);
        }
    }
}
