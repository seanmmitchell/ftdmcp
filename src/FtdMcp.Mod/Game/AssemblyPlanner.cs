using System.Runtime.CompilerServices;
using BrilliantSkies.Ai.Modules.Behaviour;
using BrilliantSkies.Ai.Modules.Manoeuvre.Examples.Ftd;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.DataManagement.CopyPasting;
using BrilliantSkies.DataManagement.Saving;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Avatar.Build.Marker;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    // A neighbouring removal intentionally invalidates normal region revisions. Keep the identity and
    // configuration of the individual source bound instead. CheckRemoval still proves connectivity.
    internal static string AssemblyRevision(Block b,string? state=null)
    {
        ulong hash=14695981039346656037UL;
        void Add(int n) => hash=unchecked((hash ^ (uint)n)*1099511628211UL);
        Add(RuntimeHelpers.GetHashCode(b));
        foreach (var c in state??State(b)) Add(c);
        return hash.ToString("x16");
    }

    internal static void ValidateAssemblySettings(Block block,Dictionary<string,string> settings)
    {
        if (settings.Count!=0) ConfigureChecked(block,settings,true);
    }
}

internal sealed partial class VesselInspector
{
    private static readonly Vector3i[] AssemblyDirs =
        {new(1,0,0),new(-1,0,0),new(0,1,0),new(0,-1,0),new(0,0,1),new(0,0,-1)};

    private static Vector3i AssemblyCell(int[] cell)
    {
        VesselPlans.Cell(cell);
        return new Vector3i(cell[0],cell[1],cell[2]);
    }

    private static AssemblyPiece SnapshotPiece(Block block)
    {
        if (block is AdvCannonAmmoIntake or LaunchpadAbstract || block.IdSet?.IgnoreFacesRestriction.Us==true)
            throw new ArgumentException("Exclude ship-bound ammunition, launchpads and blocks overriding face restrictions.");
        var locks=new List<string>();
        var settings=Settings(block,locks);
        if (settings.TryGetValue("autoControl",out var mode) && mode=="On")
        {
            foreach (var k in settings.Keys.Where(k=>k.EndsWith("Response",StringComparison.Ordinal) ||
                k.EndsWith("Scale",StringComparison.Ordinal) && k!="powerScale").ToArray())
                settings.Remove(k);
        }
        if (settings.TryGetValue("name",out var name) && name=="") settings.Remove("name");
        if (block is AIMainframe frame)
        {
            var pack=frame.Pack ?? throw new ArgumentException("Wait for the AI to initialise.");
            int represented=0;
            settings.Remove("manoeuvre");
            settings.Remove("behaviour");
            if (pack.GetSelectedManoeuvre(out var m))
            {
                if (!(m is ShipManoeuvre)) throw new ArgumentException("Only ship manoeuvre settings are portable.");
                settings["manoeuvre"]="ship";
                represented++;
            }
            if (pack.GetSelectedBehaviour(out var b))
            {
                if (!(b is BehaviourCircleAtDistance)) throw new ArgumentException("Only circle behaviour settings are portable.");
                settings["behaviour"]="circle";
                represented++;
            }
            if (pack.PackagesNotBeingRemoved.Count()!=represented)
                throw new ArgumentException("Exclude the mainframe. It has extra routines which would be lost.");
        }
        if (locks.Any(settings.ContainsKey)) throw new ArgumentException("Exclude blocks with locked controls or settings.");
        // FtD 4.4.5 SuperSaver.SerialisedLength(1) reserves seven bytes even for zero entries.
        // Unknown modules with additional native state cannot be reconstructed by a place step.
        if (settings.Keys.All(k=>k=="name") && !block.item.ExtraSettings.StructuralComponent &&
            block.GetType()!=typeof(Block) && block.GetType()!=typeof(WoodBlock) &&
            RootCopyPaster.Serialize(block,SaveCriteria.SavingOfNonDefaultValues) is { Length: >7 })
            throw new ArgumentException(block.item.ComponentId.Name+" has unmodelled native configuration. Exclude it.");
        NativeEditor.ValidateAssemblySettings(block,settings);
        var piece=new AssemblyPiece {Item=block.item.ComponentId.Guid,Cell=Point(block.LocalPosition),
            Rotation=Quats.QuaternionToIndex(block.LocalRotation),Color=block.color,Settings=settings};
        piece.Validate();
        return piece;
    }

    private static Block[] ReadAssembly(AllConstruct grid,RemovalSelection selection,int limit)
    {
        Guid? filter=selection.Block==null ? null : Resolve(selection.Block).ComponentId.Guid;
        var basics=grid.AllBasicsRestricted;
        var seen=new HashSet<Block>();
        var blocks=new List<Block>();
        foreach (var (x,y,z) in selection.Positions())
        {
            var p=new Vector3i(x,y,z);
            var b=basics.GetBlockViaLocalPosition(p);
            if (filter!=null && b?.item.ComponentId.Guid!=filter) continue;
            if (basics.GetSubConstructableViaLocalPosition(p)!=null ||
                grid.DecorationsRestricted.GetDecorations(p,out var decorations) && decorations.Count>0)
                throw new ArgumentException("The selection contains a child grid or decoration. Select ordinary blocks on one grid.");
            if (b==null || !seen.Add(b)) continue;
            if (b.IsConstructRoot || b.IsDeleted || !b.IsAlive || b.item.ItemType!=enumItemType.block ||
                !ReferenceEquals(b.GetConstructableOrSubConstructable(),grid))
                throw new ArgumentException("Only intact blocks on one grid are supported. Exclude destroyed cells and construct roots.");
            if (selection.Min is int[] min && selection.Max is int[] max &&
                b.LocalPositions.Any(c=>c.x<min[0] || c.x>max[0] || c.y<min[1] || c.y>max[1] || c.z<min[2] || c.z>max[2]))
                throw new ArgumentException("Selection cuts through "+b.item.ComponentId.Name+". Include its entire footprint.");
            blocks.Add(b);
            if (blocks.Count>limit) throw new ArgumentException($"Select at most {limit} complete blocks. Split this selection.");
        }
        if (blocks.Count==0) throw new ArgumentException("No matching live blocks in this selection.");
        return blocks.ToArray();
    }

    internal static EditOp[] SelectRemovals(MainConstruct ship,RemovalSelection selection)
    {
        var grid=Grid(ship,selection.Grid);
        var blocks=ReadAssembly(grid,selection,8192);
        // Removing a block does not require its settings to be portable. Keep only geometry
        // for support ordering, then pin each operation to its own identity and state.
        var pieces=blocks.Select(b=>new AssemblyPiece { Item=b.item.ComponentId.Guid,Cell=Point(b.LocalPosition),
            Rotation=Quats.QuaternionToIndex(b.LocalRotation) }).ToArray();
        var steps=RemovalSteps(grid,pieces,blocks,new HashSet<Block>(blocks));
        if (selection is ReplacementSelection replacement)
        {
            var target=Resolve(replacement.WithBlock);
            var rotations=pieces.ToDictionary(p=>AssemblyCell(p.Cell),p=>p.Rotation);
            foreach (var step in steps)
            {
                var rotation=rotations[AssemblyCell(step.Cell)];
                if (NativeEditor.StoredRotation(target,rotation)!=rotation)
                    throw new ArgumentException("The replacement cannot preserve a selected rotation.");
                step.Rotation=rotation;
            }
        }
        return steps;
    }

    private static EditOp[] RemovalSteps(AllConstruct grid,AssemblyPiece[] pieces,Block[] blocks,HashSet<Block> excluded)
    {
        var source=OrderAssembly(grid,pieces,excluded,true,out _);
        var map=blocks.ToDictionary(b=>b.LocalPosition);
        // Preserve the outside-in order even when the normal scheduler would prioritise
        // engines. Independent branches still proceed if a target has changed.
        return Enumerable.Reverse(source).Select((p,i)=>new EditOp { Action="remove",Grid=GridId(grid),
            Key="remove-"+(i+1),Priority=source.Length-i,Block=p.Item.ToString(),Cell=p.Cell,
            ExpectedBlock=NativeEditor.AssemblyRevision(map[AssemblyCell(p.Cell)]) }).ToArray();
    }

    private static AssemblyPiece Reflected(AssemblyPiece piece,int twicePlane)
    {
        if (twicePlane is <-8192 or >8192) throw new ArgumentException("Mirror plane is out of range.");
        var mirror=new MirrorSet(new MirrorInfo(MirrorPlane.forwardup),MirrorInfo.none);
        var source=Resolve(piece.Item.ToString());
        var native=mirror.ReflectBlock(new MirrorCopy(true,false),AssemblyCell(piece.Cell),
            Quats.IndexToQuaternion(piece.Rotation),source);
        if (native.Item==null) throw new ArgumentException("This item has no native mirror.");
        var result=piece.At(new[]{native.Pos.x+twicePlane,native.Pos.y,native.Pos.z});
        result.Item=native.Item.ComponentId.Guid;
        result.Rotation=NativeEditor.StoredRotation(native.Item,Quats.QuaternionToIndex(native.Rot));
        AssemblyPlan.MirrorSettings(result.Settings);
        result.Validate();
        var expected=NativeEditor.Footprint(source,AssemblyCell(piece.Cell),piece.Rotation)
            .Select(v=>new Vector3i(twicePlane-v.x,v.y,v.z));
        if (!new HashSet<Vector3i>(expected).SetEquals(NativeEditor.Footprint(native.Item,AssemblyCell(result.Cell),result.Rotation)))
            throw new ArgumentException("The native mirror changes the occupied shape. Inspect this part separately.");
        return result;
    }

    private static AssemblyPiece InputPiece(EditOp op,AllConstruct grid)
    {
        if (op==null || op.Action!="place" || op.Grid!=null && op.Grid!=GridId(grid) ||
            op.DependsOn==null || op.DependsOn.Length!=0 || op.ExpectedRevision!=null || op.ExpectedBlock!=null ||
            op.Settings!=null && op.Settings.Count!=0)
            throw new ArgumentException("Use independent place steps on one grid, or mirror an installed box with settings.");
        var item=Resolve(op.Block??"");
        var p=new AssemblyPiece {Item=item.ComponentId.Guid,Cell=VesselPlans.Cell(op.Cell),Color=op.Color??0,
            Rotation=NativeEditor.StoredRotation(item,NativeEditor.SemanticRotation(op,item,grid))};
        p.Validate();
        return p;
    }

    // Build an adjacency graph using rotated attachment and support directions. Flood from live
    // anchors first. Reversing that order for removal keeps every branch tied to an outside block.
    private sealed class AssemblyNode
    {
        public AssemblyPiece Piece=null!;
        public Dictionary<Vector3i,(bool attach,bool support)> Faces=new();
        public Vector3i[] Cells=null!;
        public List<AssemblyNode> Neighbours=new();
        public bool Rooted;
    }

    private static AssemblyPiece[] OrderAssembly(AllConstruct grid,AssemblyPiece[] pieces,HashSet<Block> exclude,
        bool source,out bool overlap)
    {
        overlap=false;
        var nodes=new List<AssemblyNode>();
        var map=new Dictionary<Vector3i,AssemblyNode>();
        var basics=grid.AllBasicsRestricted;
        foreach (var piece in pieces)
        {
            piece.Validate();
            var item=Resolve(piece.Item.ToString());
            if (item.ItemType!=enumItemType.block || NativeEditor.StoredRotation(item,piece.Rotation)!=piece.Rotation)
                throw new ArgumentException("Use ordinary blocks with native stored rotations.");
            var node=new AssemblyNode {Piece=piece,Cells=NativeEditor.Footprint(item,AssemblyCell(piece.Cell),piece.Rotation)};
            nodes.Add(node);
            var q=Quats.IndexToQuaternion(piece.Rotation);
            var a=item.AttachDirections;
            var s=item.SupportDirections;
            node.Faces[q*AssemblyDirs[0]]=(a.Right,s.Right);
            node.Faces[q*AssemblyDirs[1]]=(a.Left,s.Left);
            node.Faces[q*AssemblyDirs[2]]=(a.Up,s.Up);
            node.Faces[q*AssemblyDirs[3]]=(a.Down,s.Down);
            node.Faces[q*AssemblyDirs[4]]=(a.Forwards,s.Forwards);
            node.Faces[q*AssemblyDirs[5]]=(a.Back,s.Back);
            foreach (var cell in node.Cells)
            {
                if (map.ContainsKey(cell) || map.Count>=8192 || Point(cell).Any(n=>n is <-4096 or >4096))
                    throw new ArgumentException("Overlapping or out-of-bounds parts, or more than 8192 occupied cells.");
                map.Add(cell,node);
                var current=basics.GetBlockViaLocalPosition(cell);
                if (source)
                {
                    if (current==null || current.LocalPosition!=AssemblyCell(piece.Cell))
                        throw new ArgumentException("Source footprint changed. Refresh the selection.");
                }
                else
                {
                    if (basics.GetSubConstructableViaLocalPosition(cell)!=null || current!=null && !exclude.Contains(current) ||
                        grid.DecorationsRestricted.GetDecorations(cell,out var decorations) && decorations.Count>0)
                        throw new ArgumentException("Destination is occupied outside the selection at ["+string.Join(",",Point(cell))+"].");
                    if (current!=null) overlap=true;
                }
            }
        }
        foreach (var node in nodes)
        foreach (var p in node.Cells)
        foreach (var d in AssemblyDirs)
        {
            var next=p+d;
            var face=node.Faces[d];
            if (map.TryGetValue(next,out var other))
            {
                if (other==node) continue;
                var adjacent=other.Faces[-d];
                if (face.attach && adjacent.attach || face.support || adjacent.support)
                    node.Neighbours.Add(other);
            }
            else if (!node.Rooted)
            {
                var live=basics.GetBlockViaLocalPosition(next);
                if (live==null || exclude.Contains(live) || !live.IsAlive || live.IsDeleted ||
                    !ReferenceEquals(live.GetConstructableOrSubConstructable(),grid)) continue;
                bool open=live.AccessibleSupportedFromArrayDirection(d,out var supports,true);
                if (open && face.attach || supports || face.support) node.Rooted=true;
            }
        }
        var queue=new Queue<AssemblyNode>(nodes.Where(n=>n.Rooted));
        var result=new List<AssemblyPiece>();
        while (queue.Count>0)
        {
            var n=queue.Dequeue();
            result.Add(n.Piece);
            foreach (var child in n.Neighbours)
                if (!child.Rooted) { child.Rooted=true; queue.Enqueue(child); }
        }
        if (result.Count!=pieces.Length)
            throw new ArgumentException((source?"Source":"Destination")+" needs a compatible support face outside the selected blocks.");
        return result.ToArray();
    }
}
