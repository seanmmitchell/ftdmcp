using BrilliantSkies.Core.Types;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private sealed class Mount
    {
        public int[] Cell = Array.Empty<int>();
        public int Rotation;
        public string Facing => Rotation == 2 ? "aft" : "forward";
        public bool MarkedPad;
        public bool Fits;
        public string Detail = "";
        public int[]? Obstruction;
        public int[][]? LevelSightObstructions;
    }

    // Eight horizontal screening rays are deliberately conservative. They are not the game's firing check.
    private static int[][] SightLines(AllConstruct grid, Mount site, int radius)
    {
        var hits = new List<int[]>();
        var p = site.Cell;
        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            if (dx == 0 && dz == 0) continue;
            for (int step = radius + 1; step <= 48; step++)
            {
                int x = p[0] + step*dx, y = p[1]+1, z = p[2] + step*dz;
                if (grid.AllBasicsRestricted.GetAliveBlockViaLocalPosition(x,y,z) == null) continue;
                hits.Add(new[] { x,y,z });
                break;
            }
        }
        return hits.ToArray();
    }

    private static bool Free(AllConstruct grid, int x, int y, int z)
    {
        var p = new Vector3i(x,y,z);
        return grid.AllBasicsRestricted.GetBlockViaLocalPosition(p) == null &&
            grid.AllBasicsRestricted.GetSubConstructableViaLocalPosition(p) == null;
    }

    private static Mount Evaluate(AllConstruct grid, ItemDefinition item, int[] p, bool assembled)
    {
        var basics = grid.AllBasicsRestricted;
        var baseBlock = basics.GetBlockViaLocalPosition(new Vector3i(p[0],p[1]-1,p[2]));
        bool aft = p[2] < (basics.GetMin().z + basics.GetMax().z) * .5f;
        var result = new Mount { Cell = p, Rotation = aft ? 2 : 0, MarkedPad = baseBlock?.item.ComponentId.Guid == VesselPlans.Pad };
        var neg = item.SizeInfo.SizeNeg;
        var pos = item.SizeInfo.SizePos;
        bool twin = item.ComponentId.Guid == VesselPlans.Twin;
        if (item.SizeInfo.ArrayPositionsUsed > 256 || !item.AttachDirections.Down || neg.y != 0)
        {
            result.Detail = "This search requires a bottom-mounted block of at most 256 cells.";
            return result;
        }
        for (int x = -neg.x; x <= pos.x; x++)
        for (int z = -neg.z; z <= pos.z; z++)
        {
            int xx = p[0] + (aft ? -x : x), zz = p[2] + (aft ? -z : z);
            var deck = basics.GetAliveBlockViaLocalPosition(xx,p[1]-1,zz);
            if (deck == null || (!deck.item.ExtraSettings.StructuralComponent && deck.item.ComponentId.Guid != VesselPlans.Pad) ||
                !deck.item.AttachDirections.IsAll || deck.item.SizeInfo.VolumeFactor < .99f)
            {
                result.Detail = "Missing full structural support under footprint.";
                result.Obstruction = new[] { xx,p[1]-1,zz };
                return result;
            }
            for (int y = p[1]; y <= p[1] + pos.y; y++)
                if (!Free(grid,xx,y,zz))
                {
                    result.Detail = "Occupied footprint.";
                    result.Obstruction = new[] { xx,y,zz };
                    return result;
                }
        }
        if (twin || assembled)
        {
            bool Clear(int x,int y,int z)
            {
                if (Free(grid,x,y,z)) return true;
                result.Obstruction = new[] { x,y,z };
                return false;
            }
            if (!VesselPlans.ClearSweep(p,Clear,assembled ? 3 : 2))
            {
                result.Detail = "Occupied traverse or elevation clearance.";
                return result;
            }
        }
        result.Detail = twin ? "3×3×2 seat and 5×5×4 sweep clear." :
            assembled ? "One-axis base and 7×7×4 sweep clear." : "Structural support and static footprint clear.";
        result.Fits = true;
        return result;
    }

    private static List<Mount> Candidates(AllConstruct grid, ItemDefinition item, Request r, bool assembled)
    {
        if (r.Cell != null) return new List<Mount> { Evaluate(grid,item,VesselPlans.Cell(r.Cell),assembled) };
        var basics = grid.AllBasicsRestricted;
        var lo = r.Min == null ? Point(basics.GetMin()) : VesselPlans.Cell(r.Min);
        var hi = r.Max == null ? Point(basics.GetMax()) : VesselPlans.Cell(r.Max);
        if (r.Max == null) hi[1]++;
        if (Enumerable.Range(0,3).Any(i => lo[i] > hi[i])) throw new ArgumentException("Invalid mount search bounds.");
        var seeds = new HashSet<(int x,int y,int z)>();
        var marked = new HashSet<(int x,int y,int z)>();
        foreach (var b in basics.AliveAndDead.Blocks.Take(50000))
        {
            if (!b.IsAlive || b.item == null) continue;
            bool pad = b.item.ComponentId.Guid == VesselPlans.Pad;
            if (!pad && (!b.item.ExtraSettings.StructuralComponent || seeds.Count >= 8192)) continue;
            for (int i = 0; i < Math.Min(16,b.LocalPositionsCount); i++)
            {
                var c = b.LocalPositions[i];
                if (c.x < lo[0] || c.x > hi[0] || c.y+1 < lo[1] || c.y+1 > hi[1] || c.z < lo[2] || c.z > hi[2]) continue;
                if (!Free(grid,c.x,c.y+1,c.z)) continue;
                if (pad) marked.Add((c.x,c.y+1,c.z));
                else seeds.Add((c.x,c.y+1,c.z));
            }
        }
        var checkedPads = new List<Mount>();
        int middle = (lo[0]+hi[0])/2;
        foreach (var c in VesselPlans.PadCandidates(marked,middle))
            checkedPads.Add(Evaluate(grid,item,new[] { c.x,c.y,c.z },assembled));
        if (!checkedPads.Any(m => m.Fits))
        {
            foreach (var c in seeds.OrderBy(c => Math.Abs(c.x-middle)).ThenByDescending(c => c.y)
                         .ThenByDescending(c => c.z).Take(384))
            {
                var mount = Evaluate(grid,item,new[] { c.x,c.y,c.z },assembled);
                if (mount.Fits) checkedPads.Add(mount);
                if (checkedPads.Count >= 96) break;
            }
        }
        return checkedPads.OrderByDescending(m=>m.Fits).ToList();
    }

    private static EditOp[]? Guns(List<Mount> options, string grid, bool assembled)
    {
        var best = options.FirstOrDefault(m => m.Fits);
        if (best == null || (assembled && grid != "main")) return null;
        var ops = VesselPlans.Gun(best.Cell,best.Rotation == 2,assembled);
        ops[0].Grid = grid;
        if (assembled || !best.MarkedPad) return ops;
        var opposite = options.FirstOrDefault(m => m.Fits && m.MarkedPad && m.Rotation != best.Rotation &&
            Math.Abs(m.Cell[2] - best.Cell[2]) >= 5);
        if (opposite == null) return ops;
        ops[0].Key = "twin-" + best.Facing;
        var second = VesselPlans.Place("twin-" + opposite.Facing,VesselPlans.Twin,opposite.Cell,
            opposite.Rotation,grid:grid);
        return new[] { ops[0],second };
    }

    private static Reply Mounts(MainConstruct ship, AllConstruct grid, Request r)
    {
        bool assembled = r.Plan == "turret";
        string query = string.IsNullOrWhiteSpace(r.Query) ? "twin_aa" : r.Query!.Trim();
        var item = Resolve(assembled ? VesselPlans.Turret.ToString() :
            query.ToLowerInvariant() is "twin_aa" or "twin aa" or "40mm twin aa" ? VesselPlans.Twin.ToString() : query);
        var options = Candidates(grid,item,r,assembled);
        var page = options.Skip(r.Offset).Take(PageSize).ToArray();
        foreach (var m in page.Where(m => m.Fits))
            m.LevelSightObstructions = SightLines(grid,m,assembled ? 3 : 2);
        var best = options.FirstOrDefault(m => m.Fits);
        EditOp[]? proposal = null;
        if (best != null && (!assembled || grid.IsMain))
        {
            if (assembled || item.ComponentId.Guid == VesselPlans.Twin)
                proposal = Guns(options,GridId(grid),assembled);
            else if (item.ItemType == enumItemType.block)
                proposal = new[] { VesselPlans.Place("mount",item.ComponentId.Guid,best.Cell,best.Rotation) };
            if (proposal != null) proposal[0].Grid = GridId(grid);
        }
        return Data("Candidate sites only. Search prioritizes marked pads and samples other surfaces if needed. Sight obstructions sample eight level rays at anchor Y+1 up to 48 cells. Verify firing arcs and moving-grid clearance." +
            (assembled ? " A new turret changes focus. Set allowFocusChange=true on its base only after permission." : ""),
            new { r.ShipId, Grid = GridId(grid), Block = Definition(item), Examined = options.Count,
                Fits = options.Count(m => m.Fits), Selected = proposal?.Where(op => op.Grid == GridId(grid)).Select(op => op.Cell).ToArray(),
                Sites = page },
            Next(r.Offset,options.Count),proposal);
    }
}
