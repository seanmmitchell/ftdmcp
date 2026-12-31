using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    // Independent of region pages, damage baselines and editable selections.
    // A reconnect can reuse this data without holding a native object alive.
    private sealed class MapRoot
    {
        public Vector3i Cell;
        public string Name="",ExpectedBlock="";
        public Guid Guid;
        public int Rotation,Color,Size;
        public bool Clipped;
    }

    private sealed class SavedMap
    {
        public string SnapshotId="map_"+Guid.NewGuid().ToString("N"),Revision="",ShipId="",Grid="";
        public DateTimeOffset Expires;
        public WeakReference<MainConstruct> Ship=null!;
        public WeakReference<AllConstruct> Parent=null!;
        public int[] Min=null!,Max=null!;
        public RegionVolume Volume=null!;
        public List<MapRoot> Roots=new();
    }

    private readonly List<SavedMap> regionMaps=new();
    private static readonly string[] MapFields={"cell","name","guid","rotation","color","size","clipped","expectedBlock"};

    private static SavedMap CaptureMap(MainConstruct ship,AllConstruct grid,Request r,int[] lo,int[] hi)
    {
        var map=new SavedMap { ShipId=r.ShipId!,Grid=GridId(grid),Ship=new(ship),Parent=new(grid),
            Min=lo.ToArray(),Max=hi.ToArray(),Expires=DateTimeOffset.UtcNow.AddMinutes(10) };
        var reserved=new HashSet<Vector3i>();
        if (grid.IsMain && r.Brief!=null)
            foreach (var cell in r.Brief.ClearCells) reserved.Add(new Vector3i(cell[0],cell[1],cell[2]));
        var seen=new HashSet<Block>();
        var basics=grid.AllBasicsRestricted;
        char Read(int x,int y,int z,bool outside)
        {
            var p=new Vector3i(x,y,z);
            var block=basics.GetBlockViaLocalPosition(p);
            if (block!=null)
            {
                if (!outside && seen.Add(block))
                {
                    var root=block.LocalPosition;
                    map.Roots.Add(new MapRoot {
                        Cell=root,Name=block.item.ComponentId.Name,Guid=block.item.ComponentId.Guid,
                        Rotation=Quats.QuaternionToIndex(block.LocalRotation),Color=block.color,
                        ExpectedBlock=NativeEditor.AssemblyRevision(block),Size=block.LocalPositionsCount,
                        Clipped=!Inside(root,lo,hi) || block.LocalPositions.Take(block.LocalPositionsCount).Any(c=>!Inside(c,lo,hi))
                    });
                }
                return block.IsAlive && !block.IsDeleted?'#':'x';
            }
            if (outside) return '.';
            if (basics.GetSubConstructableViaLocalPosition(p)!=null) return '@';
            if (reserved.Contains(p)) return '!';
            if (grid.DecorationsRestricted.GetDecorations(p,out var decorations) && decorations.Count>0) return '*';
            return '.';
        }
        map.Volume=new RegionVolume(lo,hi,Read);
        map.Revision=ResultView.PageRevision(map.Roots.Select(b=>b.ExpectedBlock)
            .Prepend(map.Volume.SupportRevision).Prepend(map.ShipId+"/"+map.Grid+"/"+string.Join(",",lo)+"/"+string.Join(",",hi)));
        return map;
    }

    private static object Difference(SavedMap prior,SavedMap current)
    {
        var before=prior.Roots.ToDictionary(b=>b.Cell,b=>b.ExpectedBlock);
        var added=new List<int[]>();
        var changed=new List<int[]>();
        foreach (var root in current.Roots)
        {
            if (!before.TryGetValue(root.Cell,out var token)) added.Add(Point(root.Cell));
            else if (token!=root.ExpectedBlock) changed.Add(Point(root.Cell));
            before.Remove(root.Cell);
        }
        return new { From=prior.SnapshotId,PreviousRevision=prior.Revision,Added=added,Changed=changed,
            Removed=before.Keys.Select(Point).ToArray(),OccupancyChanged=prior.Volume.Cells!=current.Volume.Cells };
    }

    private Reply RegionMap(MainConstruct ship,Request r)
    {
        if (r.Plan is not ("map" or "reopen" or "compare")) return Reply.Fail("Use map, reopen or compare.");
        var fields=r.Fields??Array.Empty<string>();
        if (fields.Length>MapFields.Length || fields.Distinct().Count()!=fields.Length || fields.Any(f=>!MapFields.Contains(f)))
            return Reply.Fail("Choose distinct fields from "+string.Join(", ",MapFields)+".");
        if (r.Offset!=0 && (r.Plan!="reopen" || fields.Length==0))
            return Reply.Fail("Page root fields using reopen with snapshotId and fields.");
        RegionVolume.Validate(r.Fit,r.Support);
        var now=DateTimeOffset.UtcNow;
        regionMaps.RemoveAll(m=>m.Expires<=now);
        SavedMap map;
        object? delta=null;
        if (r.Plan=="map")
        {
            if (r.SnapshotId!=null || r.Cell!=null && (r.Min!=null || r.Max!=null))
                return Reply.Fail("Start a fresh map with min/max or cell and no snapshotId.");
            map=CaptureMap(ship,Grid(ship,r.Grid),r,VesselPlans.Cell(r.Min??r.Cell),VesselPlans.Cell(r.Max??r.Cell));
        }
        else
        {
            if (r.SnapshotId==null || r.Min!=null || r.Max!=null || r.Cell!=null)
                return Reply.Fail("Supply snapshotId and omit bounds to use the original survey.");
            var saved=regionMaps.Find(m=>m.SnapshotId==r.SnapshotId);
            if (saved==null)
                return Reply.Fail("Stale snapshot. Unknown ID, expired, evicted or Designer session changed. Capture a new map.");
            if (saved.ShipId!=r.ShipId || !saved.Ship.TryGetTarget(out var owner) || !ReferenceEquals(ship,owner))
                return Reply.Fail("Stale snapshot. Ship binding changed. Capture a new map.");
            AllConstruct grid;
            try { grid=Grid(ship,r.Grid??saved.Grid); }
            catch (ArgumentException) { return Reply.Fail("Stale snapshot. Grid is unavailable. Capture a new map."); }
            if (!saved.Parent.TryGetTarget(out var parent) || grid.Destroyed || GridId(grid)!=saved.Grid ||
                !ReferenceEquals(parent,grid))
                return Reply.Fail("Stale snapshot. Grid binding changed. Capture a new map.");
            map=saved;
            if (r.Plan=="compare")
            {
                map=CaptureMap(ship,grid,r,saved.Min,saved.Max);
                delta=Difference(saved,map);
            }
        }

        if (r.Plan!="reopen")
        {
            regionMaps.Add(map);
            if (regionMaps.Count>8) regionMaps.RemoveAt(0);
        }
        var columns=new Dictionary<string,object>();
        int count=map.Roots.Count;
        int? next=null;
        if (fields.Length!=0)
        {
            if (r.Offset>count) return Reply.Fail("Root offset exceeds snapshot size.");
            var page=map.Roots.Skip(r.Offset).Take(256).ToArray();
            if (r.Offset+page.Length<count) next=r.Offset+page.Length;
            columns["cell"]=page.Select(b=>Point(b.Cell)).ToArray();
            foreach (var field in fields)
                columns[field]=field switch {
                    "name"=>page.Select(b=>b.Name).ToArray(),
                    "guid"=>page.Select(b=>b.Guid).ToArray(),
                    "rotation"=>page.Select(b=>b.Rotation).ToArray(),
                    "color"=>page.Select(b=>b.Color).ToArray(),
                    "size"=>page.Select(b=>b.Size).ToArray(),
                    "clipped"=>page.Select(b=>b.Clipped).ToArray(),
                    "expectedBlock"=>page.Select(b=>b.ExpectedBlock).ToArray(),
                    _=>columns["cell"]
                };
        }
        string? support=r.Fit==null?null:r.Support??"none";
        (string Mask,int Count,int[][] Sample)? fit=r.Fit==null?null:map.Volume.Find(r.Fit,support!);
        return Data((r.Plan=="reopen"?"Frozen map. ":"Live scan saved. ")+
            "X fastest, then Y, then Z. Only . is free. FitMask 1 marks minimum corners. Contact is geometric. Check live clearance and attachment with preview_edit.",
            new { map.SnapshotId,map.Revision,map.ShipId,map.Grid,map.Min,map.Max,ExpiresUtc=map.Expires.ToString("O"),
                Occupancy=map.Volume.Cells,Occupied=map.Volume.Cells.Count(c=>c=='#' || c=='x'),
                Total=count,Columns=columns,r.Offset,Delta=delta,r.Fit,Support=support,
                FitMask=fit?.Mask,FitCount=fit?.Count,FitSample=fit?.Sample },next);
    }
}
