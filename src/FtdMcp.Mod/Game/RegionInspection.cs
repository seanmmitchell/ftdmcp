using BrilliantSkies.Core.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    // An item hash by itself cannot distinguish a newly painted or replaced block.
    // Cache only scalar block revisions, never references to removed blocks.
    private sealed class Snapshot
    {
        public string Token = Guid.NewGuid().ToString("N");
        public WeakReference<AllConstruct> Grid = null!;
        public string Bounds = "";
        public Dictionary<(int x,int y,int z),string> Blocks = new();
        public bool MatchesGrid(AllConstruct grid,string key) =>
            Bounds==key && Grid.TryGetTarget(out var g) && ReferenceEquals(g,grid);
    }
    private readonly Queue<Snapshot> snapshots=new();

    // Cache only the ordered indices of a fixed result. Later pages verify the
    // displayed roots afresh without rescanning a whole volume or holding blocks.
    private sealed class RegionPage
    {
        public string Token=Guid.NewGuid().ToString("N");
        public Snapshot Basis=null!;
        public string? Since;
        public bool Delta;
        public int Total,Occupied,Alive;
        public List<(int x,int y,int z)> Anchors=new();
    }
    private readonly Queue<RegionPage> regionPages=new();
    private void InvalidateRegionPages()=>regionPages.Clear();

    private Reply Region(AllConstruct grid, Request r)
    {
        var lo=VesselPlans.Cell(r.Min??r.Cell);
        var hi=VesselPlans.Cell(r.Max??r.Cell);
        var terms=Terms(r.Query);
        int volume=VesselPlans.Volume(lo,hi);
        string key=r.ShipId+"/"+string.Join(",",lo)+"/"+string.Join(",",hi)+"/"+r.Query;
        int size=LiveOptions.Current.PageSize;
        if (r.Offset<0) return Reply.Fail("Use a nonnegative page offset.");
        bool compact=r.Detail is "summary" or "exceptions";
        if (r.PageToken!=null)
        {
            if (compact) return Reply.Fail("Start a new selection without pageToken.");
            var saved=regionPages.FirstOrDefault(p=>p.Token==r.PageToken && p.Since==r.Revision &&
                p.Basis.MatchesGrid(grid,key));
            if (saved==null || saved.Alive!=grid.AllBasicsRestricted.GetNumberAliveBlocks() ||
                r.Offset>=saved.Anchors.Count) return RefreshRegion();
            var cached=CachedRegion(grid,saved,r.Offset,size,lo,hi,volume,terms);
            return cached.Ok?InlinePage(cached,r,saved.Anchors.Count,Math.Min(size,saved.Anchors.Count-r.Offset)):cached;
        }
        var before=snapshots.FirstOrDefault(s=>s.Token==r.Revision && s.MatchesGrid(grid,key));
        if (r.Revision!=null && before==null && r.Detail is "auto" or "summary" or "exceptions")
            return Reply.Fail("Unknown region revision. Restart without revision.");
        var after=new Snapshot { Grid=new WeakReference<AllConstruct>(grid),Bounds=key };
        // Share neighbour state only within this synchronous read. The next request reads afresh.
        var states=new Dictionary<Block,string>();
        // Defer settings and footprint expansion until we know the complete match count.
        var page=new List<(Block block,string revision)>(size);
        var removed=new List<int[]>();
        var index=new RegionPage { Since=r.Revision, Delta=before!=null };
        bool InPage((int x,int y,int z) anchor)
        {
            int i=index.Anchors.Count;
            index.Anchors.Add(anchor);
            return !compact && i>=r.Offset && i-r.Offset<size;
        }
        var seen=new HashSet<Block>();
        int occupied=0;
        for(int z=lo[2];z<=hi[2];z++)
        for(int y=lo[1];y<=hi[1];y++)
        for(int x=lo[0];x<=hi[0];x++)
        {
            var block=grid.AllBasicsRestricted.GetBlockViaLocalPosition(new Vector3i(x,y,z));
            if (block==null) continue;
            occupied++;
            if (!seen.Add(block) || !Matches(block.item,terms)) continue;
            var p=block.LocalPosition;
            var anchor=(p.x,p.y,p.z);
            string revision=NativeEditor.BlockRevision(block,states);
            after.Blocks[anchor]=revision;
            if (before!=null && before.Blocks.TryGetValue(anchor,out var prior) && revision==prior) continue;
            if (InPage(anchor)) page.Add((block,revision));
        }
        if (before!=null)
            foreach (var p in before.Blocks.Keys)
                if (!after.Blocks.ContainsKey(p) && InPage(p)) removed.Add(new[]{p.x,p.y,p.z});

        // Subsequent pages reuse the revision while their current snapshot is unchanged.
        var same=before!=null && index.Anchors.Count==0 ? before : snapshots.LastOrDefault(s=>s.MatchesGrid(grid,key) &&
            s.Blocks.Count==after.Blocks.Count && s.Blocks.All(p=>after.Blocks.TryGetValue(p.Key,out var v) && v==p.Value));
        if (same==null)
        {
            snapshots.Enqueue(after);
            while (snapshots.Count>24) snapshots.Dequeue();
        }
        index.Basis=same??after;
        index.Total=seen.Count;
        index.Occupied=occupied;
        index.Alive=grid.AllBasicsRestricted.GetNumberAliveBlocks();
        int count=index.Anchors.Count;
        var result=compact || r.Detail=="auto" && count>size ? null :
            RegionResult(grid,index,r.Offset,size,lo,hi,volume,page.Select(row=>BlockInfo(row.block,row.revision,
                states.TryGetValue(row.block,out var state)?state:null)).ToList(),removed);
        if (result==null || r.Detail=="auto" && OverLimit(result))
        {
            if (r.Offset!=0) return Reply.Fail("Start at offset 0 to create a selection.");
            IEnumerable<Member> Capture()
            {
                foreach (var p in index.Anchors)
                {
                    var cell=new Vector3i(p.x,p.y,p.z);
                    if (!index.Basis.Blocks.ContainsKey(p))
                    {
                        yield return Missing(grid,cell,"removed");
                        continue;
                    }
                    var b=grid.AllBasicsRestricted.GetBlockViaLocalPosition(cell);
                    if (b==null || b.LocalPosition!=cell) throw new ArgumentException("Region changed during selection. Refresh.");
                    var member=CaptureMember(grid,b,r.Brief,states.TryGetValue(b,out var state)?state:null);
                    member.Clipped=member.Cells.Any(c=>!Inside(c,lo,hi));
                    yield return member;
                }
            }
            return Freeze(grid.IsMain?(MainConstruct)grid:grid.Main,r,GridId(grid),Capture(),index.Basis.Token,
                new { Min=lo,Max=hi,Query=r.Query,index.Delta,index.Occupied,Matching=index.Basis.Blocks.Count });
        }
        if (index.Anchors.Count-r.Offset>size)
        {
            regionPages.Enqueue(index);
            while (regionPages.Count>12) regionPages.Dequeue();
        }
        return InlinePage(result,r,count,page.Count+removed.Count);
    }

    private static Reply RefreshRegion()=>Reply.Fail("Region selection changed or expired. Restart at offset 0 without pageToken.");

    private static Reply CachedRegion(AllConstruct grid,RegionPage index,int offset,int size,
        int[] lo,int[] hi,int volume,string[] terms)
    {
        var page=new List<object>(size);
        var removed=new List<int[]>();
        var states=new Dictionary<Block,string>();
        foreach (var p in index.Anchors.Skip(offset).Take(size))
        {
            var cell=new Vector3i(p.x,p.y,p.z);
            var b=grid.AllBasicsRestricted.GetBlockViaLocalPosition(cell);
            if (!index.Basis.Blocks.TryGetValue(p,out var expected))
            {
                if (b!=null && b.LocalPosition==cell && Matches(b.item,terms)) return RefreshRegion();
                removed.Add(new[]{p.x,p.y,p.z});
                continue;
            }
            if (b==null || b.LocalPosition!=cell || NativeEditor.BlockRevision(b,states)!=expected) return RefreshRegion();
            page.Add(BlockInfo(b,expected,states.TryGetValue(b,out var state)?state:null));
        }
        return RegionResult(grid,index,offset,size,lo,hi,volume,page,removed);
    }

    private static Reply RegionResult(AllConstruct grid,RegionPage index,int offset,int size,
        int[] lo,int[] hi,int volume,List<object> page,List<int[]> removed)
    {
        int changes=index.Anchors.Count;
        int? next=offset<changes-size?offset+size:null;
        return Data((index.Delta?"Changed blocks and removed anchors. ":"Full region. ")+
            (next.HasValue?"For stable pages use PageToken, NextOffset and the original inputs. ":"")+
            "Revision reflects the initial scan. Use it to check for later changes.",
            new { Grid=GridId(grid), Min=lo, Max=hi, Cells=volume, index.Occupied, index.Total,
                Matching=index.Basis.Blocks.Count, index.Delta, Revision=index.Basis.Token,
                PageToken=next.HasValue?index.Token:null, Changes=changes, Blocks=page, Removed=removed },next);
    }
}
