using BrilliantSkies.Core;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Avatar.Build.UndoRedo;
using BrilliantSkies.Ui.Displayer;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    // Accessed on the game thread. Membership is immutable and never keeps a ship or block alive.
    private sealed class Member
    {
        public string Grid="",Kind="blockRoot",Name="",Material="unknown";
        public Guid Item;
        public Vector3i Anchor;
        public Vector3i[] Cells=Array.Empty<Vector3i>();
        public int Rotation;
        public bool Structural,Protected,Clipped;
        public double? Health,Mass;
        public string? Revision,Loss;
        public WeakReference<Block>? Original;
        public WeakReference<AllConstruct> Parent=null!;
        // A destroyed block and its former live version refer to the same physical root.
        // A missing baseline entry can coexist with a replacement at that anchor.
        public (string,Vector3i,bool) Key => (Grid,Anchor,Kind=="missing");
    }

    private sealed class Frozen
    {
        public string Id="sel_"+Guid.NewGuid().ToString("N"),ShipId="",Grid="",Source="";
        public string? Revision;
        public object? Scope;
        public WeakReference<MainConstruct> Ship=null!;
        public long Expires=DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds();
        public Member[] Members=Array.Empty<Member>();
        public int Cells;
    }

    private const int MaxMembers=8192,MaxCells=65536;
    private readonly List<Frozen> selections=new();
    private string? selectionOwner;
    private ArmorRefitVariants? materials;

    internal void BindSelections(string actor)
    {
        if (actor==selectionOwner) return;
        selections.Clear();
        regionMaps.Clear();
        selectionOwner=actor;
    }

    private void ExpireSelections()
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        selections.RemoveAll(s=>s.Expires<=now || !s.Ship.TryGetTarget(out var ship) || ship.Destroyed);
    }

    private Frozen Selection(MainConstruct ship,string? shipId,string? id)
    {
        ExpireSelections();
        var set=selections.Find(s=>s.Id==id && s.ShipId==shipId && s.Ship.TryGetTarget(out var owner) && ReferenceEquals(owner,ship));
        return set??throw new ArgumentException("Selection unavailable for this ship and builder. Search again after expiry, release or reload.");
    }

    private static bool KnownMaterial(string value) => value.Equals("unknown",StringComparison.OrdinalIgnoreCase) ||
        Enumerable.Range(0,(int)BlockMaterial.NumberOfEntries).Any(i=>value.Equals(((BlockMaterial)i).ToString(),StringComparison.OrdinalIgnoreCase));

    private static bool Inside(Vector3i c,int[] min,int[] max) =>
        c.x>=min[0] && c.x<=max[0] && c.y>=min[1] && c.y<=max[1] && c.z>=min[2] && c.z<=max[2];

    private static bool Protected(Member m,DesignBrief? brief) => brief!=null &&
        (brief.LockedDrives.Any(d=>d.Grid==m.Grid && d.Cell[0]==m.Anchor.x && d.Cell[1]==m.Anchor.y && d.Cell[2]==m.Anchor.z) ||
        m.Grid=="main" && brief.ClearCells.Any(p=>m.Cells.Contains(new Vector3i(p[0],p[1],p[2]))));

    private string SelectionMaterial(Block block)
    {
        int material=(materials??=ArmorRefitVariants.FromLoadedItems()).MaterialOf(block.item);
        return material>=0 && material<(int)BlockMaterial.NumberOfEntries
            ? ((BlockMaterial)material).ToString().ToLowerInvariant() : "unknown";
    }

    private Member CaptureMember(AllConstruct grid,Block b,DesignBrief? brief,string? state=null)
    {
        if (b.LocalPositionsCount<1 || b.LocalPositionsCount>MaxCells)
            throw new ArgumentException("Unsupported block footprint. No selection created.");
        var item=b.item;
        var m=new Member { Grid=GridId(grid), Parent=new(grid), Anchor=b.LocalPosition, Original=new(b),
            Kind=b.IsAlive?"blockRoot":"destroyed", Item=item.ComponentId.Guid, Name=item.ComponentId.Name,
            Cells=b.LocalPositions.Take(b.LocalPositionsCount).ToArray(), Structural=item.ExtraSettings.StructuralComponent,
            Material=SelectionMaterial(b),
            Mass=item.Weight, Health=b.MaximumHealth>0?100.0*b.CurrentHealth/b.MaximumHealth:null,
            Rotation=Quats.QuaternionToIndex(b.LocalRotation),Revision=b.IsAlive?NativeEditor.AssemblyRevision(b,state):null };
        m.Protected=Protected(m,brief);
        return m;
    }

    private static Member Missing(AllConstruct grid,Vector3i anchor,string reason,BaselineBlock? baseline=null) =>
        new() { Grid=GridId(grid),Parent=new(grid),Anchor=anchor,Kind="missing",Loss=reason,
            Name=baseline?.Name??"",Item=baseline?.Id??Guid.Empty,Rotation=baseline?.Rotation??0,
            Material=baseline?.Material??"unknown",Structural=baseline?.Structural??false };

    private static string? Problem(Member m,MainConstruct ship,DesignBrief? brief) =>
        Problem(m,ship,Protected(m,brief),false);

    private static string? Problem(Member m,MainConstruct ship,bool isProtected,bool fresh)
    {
        if (m.Kind!="blockRoot") return m.Loss??m.Kind;
        if (!m.Original!.TryGetTarget(out var b) || b.IsDeleted || !b.IsAlive) return "stale";
        // The initial synchronous scan already captured identity, state and protection.
        // All later reads, refinements and previews must recheck them on the game thread.
        if (!fresh)
        {
            if (!m.Parent.TryGetTarget(out var grid) || grid.Destroyed ||
                !(grid.IsMain?ReferenceEquals(grid,ship):ship.AllSubConstructsPerIndex.Any(g=>ReferenceEquals(grid,g) && GridId(g)==m.Grid)))
                return "grid_unavailable";
            if (!ReferenceEquals(grid.AllBasicsRestricted.GetBlockViaLocalPosition(m.Anchor),b)) return "stale";
            if (b.item.ComponentId.Guid!=m.Item || NativeEditor.AssemblyRevision(b)!=m.Revision ||
                m.Cells.Length!=b.LocalPositionsCount || !m.Cells.SequenceEqual(b.LocalPositions.Take(b.LocalPositionsCount)))
                return "changed";
            if (isProtected!=m.Protected) return "protection_changed";
        }
        if (m.Protected) return "protected";
        if (m.Clipped) return "incomplete_footprint";
        if (b.IsConstructRoot) return "construct_root";
        return null;
    }

    private static ArgumentException TooLarge() =>
        new("Selection exceeds 8192 roots or 65536 cells. Narrow the query or page detail=full. No partial ID was created.");

    private Reply Freeze(MainConstruct ship,Request r,string grid,IEnumerable<Member> members,string? revision=null,object? scope=null)
    {
        var set=new Frozen { Ship=new(ship),ShipId=r.ShipId!,Grid=grid,Source=r.Action,Revision=revision,Scope=scope };
        var rows=new List<Member>();
        foreach (var row in members)
        {
            if (rows.Count>=MaxMembers || (set.Cells+=row.Cells.Length)>MaxCells) throw TooLarge();
            rows.Add(row);
        }
        set.Members=rows.ToArray();
        var reply=SelectionPage(ship,set,r);
        if (!reply.Ok) return reply;
        ExpireSelections();
        while (selections.Count>=24 || selections.Sum(s=>s.Cells)+set.Cells>196608)
            selections.RemoveAt(selections.FindIndex(s=>s.Id!=r.SelectionId && s.Id!=r.OtherSelectionId));
        selections.Add(set);
        return reply;
    }

    internal EditOp[] PlanSelection(MainConstruct ship,string id,DesignBrief? brief,RemovalSelection input)
    {
        if (input.SelectionId==null) return SelectRemovals(ship,input);
        input.Validate();
        var set=Selection(ship,id,input.SelectionId);
        if (set.Grid=="all" || input.Grid!=null && input.Grid!=set.Grid)
            throw new ArgumentException("Select a single matching grid with refine_selection.");
        if (set.Members.Length==0) throw new ArgumentException("Cannot edit an empty selection.");
        var problems=set.Members.Select(m=>Problem(m,ship,brief)).Where(p=>p!=null).GroupBy(p=>p).ToArray();
        if (problems.Length>0) throw new ArgumentException("No preview created. "+
            string.Join(", ",problems.Select(g=>g.Count()+" "+g.Key))+". Inspect exceptions and refine with validOnly or search again.");
        RemovalSelection frozen=input is ReplacementSelection replacement ?
            new ReplacementSelection { WithBlock=replacement.WithBlock } : new RemovalSelection();
        frozen.Grid=set.Grid;
        frozen.Cells=set.Members.Select(m=>Point(m.Anchor)).ToArray();
        var steps=SelectRemovals(ship,frozen);
        var expected=set.Members.ToDictionary(m=>m.Anchor,m=>m.Revision);
        if (steps.Length!=expected.Count || steps.Any(s=>!expected.TryGetValue(AssemblyCell(s.Cell),out var rev) || rev!=s.ExpectedBlock))
            throw new ArgumentException("Selection changed. Inspect exceptions before previewing again.");
        return steps;
    }
}
