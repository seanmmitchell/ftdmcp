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
        if (r.PageToken!=null)
        {
            var saved=regionPages.FirstOrDefault(p=>p.Token==r.PageToken && p.Since==r.Revision &&
                p.Basis.MatchesGrid(grid,key));
            if (saved==null || saved.Alive!=grid.AllBasicsRestricted.GetNumberAliveBlocks() ||
                r.Offset>=saved.Anchors.Count) return RefreshRegion();
            return CachedRegion(grid,saved,r.Offset,size,lo,hi,volume,terms);
        }
        var before=snapshots.FirstOrDefault(s=>s.Token==r.Revision && s.MatchesGrid(grid,key));
        var after=new Snapshot { Grid=new WeakReference<AllConstruct>(grid),Bounds=key };
        // Share neighbour state only within this synchronous read. The next request reads afresh.
        var states=new Dictionary<Block,string>();
        var page=new List<object>(size);
        var removed=new List<int[]>();
        var index=new RegionPage { Since=r.Revision, Delta=before!=null };
        bool InPage((int x,int y,int z) anchor)
        {
            int i=index.Anchors.Count;
            index.Anchors.Add(anchor);
            return i>=r.Offset && i-r.Offset<size;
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
            if (InPage(anchor)) page.Add(BlockInfo(block,revision,states.TryGetValue(block,out var state)?state:null));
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
        if (index.Anchors.Count-r.Offset>size)
        {
            regionPages.Enqueue(index);
            while (regionPages.Count>12) regionPages.Dequeue();
        }
        return RegionResult(grid,index,r.Offset,size,lo,hi,volume,page,removed);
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
