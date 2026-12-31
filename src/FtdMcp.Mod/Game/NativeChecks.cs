using System.Runtime.CompilerServices;
using BrilliantSkies.Core;
using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Avatar.Build.UndoRedo;
using BrilliantSkies.Ftd.Constructs.Modules.All.Damage;
using BrilliantSkies.Ftd.Planets.World.Unlocks;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    private static readonly Vector3i[] Directions =
    {
        new(1,0,0), new(-1,0,0), new(0,1,0), new(0,-1,0), new(0,0,1), new(0,0,-1)
    };

    internal static int Rotation(EditOp op)
    {
        int index = op.Rotation ?? op.Facing?.ToLowerInvariant() switch
        {
            "forward" => 0, "right" or "starboard" => 1, "aft" => 2, "left" or "port" => 3,
            "down" => 4, "up" => 8,
            _ => throw new ArgumentException("Use forward, aft, left, right, up, down or a native rotation index.")
        };
        if (index is < 0 or > 23) throw new ArgumentException("Native rotation must be between 0 and 23.");
        return index;
    }

    // FtD 4.4.5 Block.Initialise resets LocalRotation to identity for these items. The flag is
    // per item, even within one material family (metal cubes are fixed, their beams can turn).
    internal static int StoredRotation(ItemDefinition item, int requested) =>
        item.ItemType == enumItemType.block && item.ExtraSettings.LocalRotationToForward ? 0 : requested;

    private static void CheckAuthority(MainConstruct ship, AllConstruct grid, IEnumerable<Vector3i> cells)
    {
        if (ship.Destroyed || grid.Destroyed || !ReferenceEquals(grid.Main, ship) || ship.GetForce()?.IsInPlay != true ||
            !GAME_STATE.HasTeam || ship.Team != GAME_STATE.MyTeam || ship.GetConstructableType() != enumConstructableTypes.vehicle)
            throw new ArgumentException("Choose a live vehicle on your own team.");
        if (Net.IsClient || ship.undoRedo is not UndoRedoModuleHost)
            throw new ArgumentException("Host confirmation is required. This client cannot verify native edit ownership.");
        if (cBuild.GetSingleton() == null) throw new ArgumentException("The native build controls are unavailable.");
        foreach (var cell in cells)
            if (Authority.DeniedAt(ship, grid.SafeLocalToGlobal(cell)) is { } reason)
                throw new ArgumentException(reason);
    }

    private static void CheckUnlocked(MainConstruct ship, ItemDefinition item)
    {
        // StripForPlayer modifies its input. The scratch blueprint is never placed or saved.
        bool child = item.ItemType == enumItemType.subconstructable;
        int id = child ? VesselInspector.Resolve(item.ActiveBlockLink.Reference.Guid.ToString()).ComponentId.RuntimeId
            : item.ComponentId.RuntimeId;
        var test = new Blueprint(ship.CreatorDetails)
        {
            ItemNumber = child ? item.ComponentId.RuntimeId : ship.Item.ComponentId.RuntimeId,
            BlockIds = new[] { id }, BLP = new[] { Vector3.zero },
            BLR = new int[1], BCI = new int[1], BlockState = new DeadState[1],
            BlockData = Array.Empty<byte>(), BlockStringData = Array.Empty<string>(),
            BlockStringDataIds = Array.Empty<int>(), TotalBlockCount = 1, AliveCount = 1
        };
        if (LockedBlocks.StripForPlayer(test, false, out var removed) == null || removed != 0 ||
            test.BlockIds.Length != 1 || test.BlockIds[0] != id)
            throw new ArgumentException("This block is locked in the current game.");
    }

    internal static Vector3i[] Footprint(ItemDefinition item, Vector3i origin, int rotation)
    {
        var size = item.SizeInfo;
        if (size == null || size.ArrayPositionsUsed is <= 0 or > 4096)
            throw new ArgumentException("This item's footprint is unavailable or too large to check safely.");
        var cells = new Vector3i[size.ArrayPositionsUsed];
        var orientation = Quats.IndexToQuaternion(rotation);
        for (int i = 0; i < cells.Length; i++) cells[i] = size.GetPosition(i, origin, orientation);
        return cells;
    }

    private Change Prepare(MainConstruct ship, EditOp op, string key,double reserve)
    {
        var grid = ResolveGrid(ship, op, key) ?? throw new ArgumentException("The requested grid is not live yet.");
        VesselPlans.Cell(op.Cell);
        var c = new Change
        {
            Ship = ship, Grid = grid, Position = new Vector3i(op.Cell[0], op.Cell[1], op.Cell[2]),
            Action = op.Action, Step = new EditStep { Key = op.Key }
        };
        try
        {
            if (op.Action == "prefab") return PrepareDeck(c,op);
            if (op.Action is not ("place" or "remove" or "replace" or "rotate" or "configure"))
                throw new ArgumentException("Use place, remove, replace, rotate or configure.");
            var old = c.Before = Current(c);
            bool configuredAfterPlacement=false;
            if (op.Color.HasValue && (op.Action!="place" || op.Color is <0 or >31))
                throw new ArgumentException("Only placement accepts a palette index from 0 to 31.");
            if (op.Color.HasValue) c.Color=op.Color.Value;
            if (op.Action != "place")
            {
                if (old == null || !old.IsAlive || old.IsDeleted || old.LocalPosition != c.Position ||
                    !ReferenceEquals(old.GetConstructableOrSubConstructable(), grid))
                    throw new ArgumentException("Target a live block's root cell on its own grid.");
                c.BeforeState = State(old);
                if (op.ExpectedBlock!=null && AssemblyRevision(old,c.BeforeState)!=op.ExpectedBlock)
                    throw new ArgumentException("The assembly block or its state changed. Refresh the assembly plan.");
                c.BeforeItem = old.item;
                c.BeforeRotation = old.LocalRotation;
                c.Color = old.color;
                // A dependent update at the same cell may only configure the verified object,
                // even if a player has since placed an identical block at that position.
                var prefix = key.Substring(0,key.LastIndexOf('/') + 1);
                foreach (var dep in op.DependsOn)
                {
                    if (!records.TryGetValue(prefix + dep,out var prior)) continue;
                    bool sameCell = ReferenceEquals(grid,prior.Grid) && prior.Position == c.Position;
                    bool active = ReferenceEquals(grid,prior.Child) && old.IsConstructRoot;
                    if ((sameCell || active) && (!prior.Confirmed || prior.Reversing || !SameGrid(prior,ship) ||
                        !Applied(prior) || !ReferenceEquals(old, active ? prior.Child?.ActiveBlock : prior.After)))
                        throw new ArgumentException("The prerequisite block is no longer unchanged at this cell.");
                    if ((sameCell || active) && prior.Action is "place" or "replace") configuredAfterPlacement=true;
                }
            }
            c.Item = op.Action is "place" or "replace" ? VesselInspector.Resolve(op.Block ?? "") : old!.item;
            if (op.Action is not ("place" or "replace") && !string.IsNullOrWhiteSpace(op.Block) &&
                VesselInspector.Resolve(op.Block!).ComponentId.Guid != c.Item.ComponentId.Guid)
                throw new ArgumentException("The current block does not match the requested item.");
            bool adding = op.Action is "place" or "replace" or "rotate";
            int requested = adding ? SemanticRotation(op,c.Item,grid) : Quats.QuaternionToIndex(old!.LocalRotation);
            c.Rotation = adding ? StoredRotation(c.Item,requested) : requested;
            c.Step.Rotation=c.Rotation;
            if (op.Action == "rotate" && c.Item.ExtraSettings.LocalRotationToForward)
                throw new ArgumentException($"{c.Item.ComponentId.Name} is fixed at rotation 0 by FtD. No block was changed.");
            if (requested != c.Rotation)
            {
                if (c.Item.SizeInfo.ArrayPositionsUsed != 1)
                    throw new ArgumentException("FtD forces this item to rotation 0. Preview its forward footprint instead.");
                c.RotationNote = " FtD fixes this block at rotation 0.";
            }
            c.Cells = adding ? Footprint(c.Item, c.Position, c.Rotation) : old!.LocalPositions.ToArray();
            c.Step.Cells = c.Cells.Select(p => new[] { p.x,p.y,p.z }).ToArray();
            c.Step.Revision = LocalRevision(c);
            if (adding && !Authority.IsFreeBuild(ship)) c.Step.Cost = c.Item.GetInventoryMaterialCostWithResources();
            CheckAuthority(ship, grid, c.Cells);

            bool turret = c.Item.ItemType == enumItemType.subconstructable;
            if (op.Action == "configure")
            {
                c.Settings = ConfigureChecked(old!, op.Settings,configuredAfterPlacement);
                c.Step.Reversible = c.Settings.All(s=>s.Reversible);
                if (op.Settings!.ContainsKey("desiredGauge") || op.Settings.ContainsKey("barrelCount"))
                    c.RotationNote += " FtD may unload incompatible rounds. Undo restores settings only.";
            }
            else if (turret)
            {
                if (op.Action != "place" || grid != ship || c.Item.ComponentId.Guid != VesselPlans.Turret ||
                    grid.StackingLevel >= SubConstruct.MAX_STACKING_LEVEL)
                    throw new ArgumentException("Only creation of a one-axis turret on the main hull is supported.");
                if (op.Settings?.Count != 1 || !op.Settings.TryGetValue("allowFocusChange", out var allow) ||
                    !bool.TryParse(allow, out var accepted) || !accepted)
                    throw new ArgumentException("A new turret may switch build focus. Set allowFocusChange=true for this step.");
            }
            else
            {
                if (op.Settings?.Count > 0)
                    ValidateInlineDrive(op,c);
                else if (op.Action is "place" or "replace" && VehicleProfiles.PropellerDiameter(c.Item.Code?.ClassName)>0)
                    PlanDefaultPropeller(ship,c,reserve);
                if (c.Item.ItemType != enumItemType.block)
                    throw new ArgumentException("This operation requires an ordinary block.");
                if (op.Action != "place")
                {
                    CheckRemoval(grid,old!);
                    if (!new HashSet<Vector3i>(old!.LocalPositions).SetEquals(c.Cells))
                        throw new ArgumentException("Replacement and rotation must occupy exactly the old footprint.");
                    if (adding && c.Item.ComponentId.Guid == old.item.ComponentId.Guid &&
                        c.Rotation == Quats.QuaternionToIndex(old.LocalRotation))
                        throw new ArgumentException("The requested block and orientation already match.");
                    if (op.Action == "rotate" && !SimpleStructural(old) &&
                        !(old is AdvCannonVenting or AdvCannonGaugeIncrease && string.IsNullOrEmpty(old.IdSet.Name.Us) &&
                          !old.IdSet.IgnoreFacesRestriction.Us && old.GetHealthFraction()>=1f))
                        throw new ArgumentException("FtD rotates by replacing the block. Custom settings could be lost.");
                }
                c.Step.Reversible = op.Action == "place" || SimpleStructural(old!);
            }

            if (adding)
            {
                CheckUnlocked(ship,c.Item);
                var q = Quats.IndexToQuaternion(c.Rotation);
                if (op.Action == "place" && (old != null || !Matches(c,null) ||
                    !BuildChecks.LongBlockInterferenceChecker(grid,c.Position,q,c.Item,true)))
                    throw new ArgumentException("The requested footprint overlaps a block or child grid.");
                if (!c.Item.ExtraSettings.CanYouPlaceOnThis(grid) ||
                    !BuildChecks.CheckWithBlockWhetherItCanBePlaced(c.Item,grid))
                    throw new ArgumentException("FtD does not allow this block on the requested grid.");
                if (!Supported(c,q))
                    throw new ArgumentException("The block needs a compatible live support face.");
                if (op.Action == "place" && !turret) c.OriginalAnchor = SingleAnchor(c);
                if (!BuildChecks.CheckResourceCost(ship.Team, grid.SafeLocalToGlobal(c.Position), c.Item))
                {
                    c.Step.Status = "waiting_materials";
                    c.Step.Message = "FtD reports insufficient materials at this location.";
                    return c;
                }
            }
            c.Step.Status = "ready";
            c.Step.Message = (turret ? "New turret may change build focus. It cannot be automatically reversed." :
                c.Step.Reversible ? "Native checks passed." : "Native checks passed. Automatic reversal is unavailable.") + c.RotationNote;
            if (op.Action=="remove") c.Step.Message=$"Remove {c.Item.ComponentId.Name}. "+c.Step.Message;
        }
        catch (Exception ex)
        {
            c.Step.Status = "invalid";
            c.Step.Message = ex.Message;
        }
        return c;
    }

    private static bool Supported(Change c, Quaternion q) =>
        BuildChecks.CanIPlaceHere(c.Grid,c.Position,q,c.Item) &&
        c.Grid.AllBasics.CanIPlaceHere(c.Position,q,c.Item,false,false) == CanIPlaceResult.Yes;

    // Include the six adjacent faces and decoration anchors. An item at the same position and
    // orientation does not imply its supporting blocks or the player's attachments are unchanged.
    internal static string BlockRevision(Block b,Dictionary<Block,string>? states=null) =>
        LocalRevision((AllConstruct)b.GetConstructableOrSubConstructable(), b.LocalPositions,states);

    private static string LocalRevision(Change c) => LocalRevision(c.Grid,c.Cells);

    private static string LocalRevision(AllConstruct grid, IEnumerable<Vector3i> cells,Dictionary<Block,string>? states=null)
    {
        var visited = new HashSet<Vector3i>();
        var blocks = new HashSet<Block>();
        ulong hash = 14695981039346656037UL;
        void Add(int n) => hash = unchecked((hash ^ (uint)n) * 1099511628211UL);
        void Include(Vector3i cell)
        {
            if (!visited.Add(cell)) return;
            Add(cell.x); Add(cell.y); Add(cell.z);
            var b = grid.AllBasicsRestricted.GetBlockViaLocalPosition(cell);
            Add(b == null ? 0 : RuntimeHelpers.GetHashCode(b));
            if (b != null && blocks.Add(b))
            {
                if (states==null || !states.TryGetValue(b,out var state))
                {
                    state=State(b);
                    if (states!=null) states[b]=state;
                }
                foreach (var ch in state) Add(ch);
            }
            var child = grid.AllBasicsRestricted.GetSubConstructableViaLocalPosition(cell);
            Add(child == null ? 0 : RuntimeHelpers.GetHashCode(child));
            if (grid.DecorationsRestricted.GetDecorations(cell,out var decorations))
                foreach (var d in decorations) Add(RuntimeHelpers.GetHashCode(d));
        }
        Add(RuntimeHelpers.GetHashCode(grid));
        foreach (var p in cells.OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z))
        {
            Include(p);
            foreach (var dir in Directions) Include(p + dir);
        }
        return hash.ToString("x16");
    }

    private static bool SimpleStructural(Block b) =>
        (b.GetType() == typeof(Block) || b.GetType() == typeof(WoodBlock)) &&
        b.item.ExtraSettings.StructuralComponent && !b.IsConstructRoot &&
        string.IsNullOrEmpty(b.IdSet.Name.Us) && !b.IdSet.IgnoreFacesRestriction.Us && b.GetHealthFraction() >= 1f;

    private static bool Stable(Block? b) => b is { IsAlive: true, IsDeleted: false, IsConstructRoot: false };

    private static bool IsIsolatedAddition(Change c)
    {
        if (c.Grid != c.Ship || c.Grid.AllBasicsRestricted.GetNumberDeadBlocks() != 0 ||
            c.Grid.Damage.DoDamageCalcs || c.Grid.Damage.EndangeredBlocks != 0) return false;
        return c.OriginalAnchor != null && ReferenceEquals(c.OriginalAnchor, SingleAnchor(c)) &&
            Stable(c.OriginalAnchor) && c.OriginalAnchor.item.ExtraSettings.StructuralComponent;
    }

    private static Block? SingleAnchor(Change c)
    {
        // A plain leaf touching only one surviving block cannot bridge two other parts of the hull.
        Block? anchor = null;
        foreach (var p in c.Cells)
        foreach (var dir in Directions)
        {
            var other = c.Grid.AllBasicsRestricted.GetBlockViaLocalPosition(p + dir);
            if (other == null || ReferenceEquals(other,c.After)) continue;
            if (anchor != null && !ReferenceEquals(anchor, other)) return null;
            anchor = other;
        }
        return anchor;
    }

    // One cluster gets the same search as a single block. The group cap bounds the time spent in one frame.
    private const int ClusterSearchCells = 4096, GroupSearchCells = 16384;

    private static void CheckRemoval(AllConstruct grid, params Block[] removed)
    {
        var basics = grid.AllBasicsRestricted;
        var excluded = new HashSet<Block>(removed);
        if (removed.Length == 0 || removed.Length != excluded.Count || basics.GetNumberAliveBlocks() <= removed.Length ||
            removed.Any(old => !Stable(old) || old.item.ItemType != enumItemType.block || !old.CanIRemoveBlock()))
            throw new ArgumentException("FtD cannot remove these blocks safely.");
        // A support path through a cluster of touching blocks enters and leaves by the cluster's own neighbours.
        // If those stay linked without any removed block, every such path has a detour and the grid stays whole.
        // Distant clusters need no proven route to each other, so targets can be spread along a large hull.
        int budget = GroupSearchCells;
        foreach (var cluster in Clusters(grid, removed)) CheckCluster(grid, cluster, excluded, ref budget);
    }

    private static List<List<Block>> Clusters(AllConstruct grid, Block[] removed)
    {
        var basics = grid.AllBasicsRestricted;
        var left = new HashSet<Block>(removed);
        var result = new List<List<Block>>();
        foreach (var root in removed)
        {
            if (!left.Remove(root)) continue;
            var cluster = new List<Block> { root };
            for (int i = 0; i < cluster.Count; i++)
            foreach (var p in cluster[i].LocalPositions)
            foreach (var dir in Directions)
            {
                var other = basics.GetBlockViaLocalPosition(p + dir);
                if (other != null && left.Remove(other)) cluster.Add(other);
            }
            result.Add(cluster);
        }
        return result;
    }

    private static void CheckCluster(AllConstruct grid, List<Block> cluster, HashSet<Block> excluded, ref int budget)
    {
        var basics = grid.AllBasicsRestricted;
        var adjacent = new HashSet<Block>();
        foreach (var old in cluster)
        foreach (var p in old.LocalPositions)
        {
            if (!ReferenceEquals(old, basics.GetBlockViaLocalPosition(p)) ||
                basics.GetSubConstructableViaLocalPosition(p) != null ||
                grid.DecorationsRestricted.GetDecorations(p,out var decorations) && decorations.Count != 0)
                throw new ArgumentException("The footprint changed or contains an attachment.");
            foreach (var dir in Directions)
            {
                var other = basics.GetBlockViaLocalPosition(p + dir);
                if (other == null || excluded.Contains(other)) continue;
                if (other.IsConstructRoot && grid is SubConstruct child && ReferenceEquals(other,child.ActiveBlock))
                    adjacent.Add(other);
                else if (!Stable(other)) throw new ArgumentException("A damaged block or subconstruct may depend on this cell.");
                else adjacent.Add(other);
            }
        }
        if (adjacent.Count == 0) throw new ArgumentException("Cannot verify connections around this block.");
        if (adjacent.Count == 1) return;

        // Prove an alternative support path between all surviving neighbours without changing the grid.
        // FtD's ConstructableDamage queues actual disconnections and cannot be used for a dry run.
        var seen = new HashSet<Block>(excluded);
        var work = new Queue<Block>();
        var first = adjacent.First();
        seen.Add(first);
        work.Enqueue(first);
        adjacent.Remove(first);
        int remaining = Math.Min(ClusterSearchCells, budget);
        while (work.Count > 0 && remaining > 0)
        {
            var block = work.Dequeue();
            foreach (var p in block.LocalPositions)
            {
                if (--remaining < 0) break;
                budget--;
                foreach (var dir in Directions)
                {
                    var other = basics.GetBlockViaLocalPosition(p + dir);
                    if (other == null || seen.Contains(other) || other.IsDeleted || !other.IsAlive ||
                        !ReferenceEquals(other.GetConstructableOrSubConstructable(), grid)) continue;
                    bool a = block.AccessibleSupportedFromArrayDirection(-dir, out var aSupports, true);
                    bool b = other.AccessibleSupportedFromArrayDirection(dir, out var bSupports, true);
                    if (!(a && b || aSupports || bSupports)) continue;
                    if (adjacent.Remove(other) && adjacent.Count == 0) return;
                    seen.Add(other);
                    work.Enqueue(other);
                }
            }
        }
        throw new ArgumentException("Cannot prove that the remaining blocks will stay connected.");
    }
}
