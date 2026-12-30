using BrilliantSkies.Core;
using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Avatar.Build.UndoRedo;
using BrilliantSkies.Ftd.Planets.Instances;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    // A deliberately narrow prefab contract. All pieces are vanilla rectangular structural beams
    // on one main grid, with no user files, nested vehicles, attachments or implicit mirror settings.
    private static Change PrepareDeck(Change c, EditOp op)
    {
        if (Net.IsConnected || !InstanceSpecification.i.Header.IsSinglePlayerDesigner || c.Grid != c.Ship)
            throw new ArgumentException("Deck prefabs require solo Designer and the main hull. Use individual placements here.");
        if (op.Settings is not { Count: 2 } options || !options.TryGetValue("length",out var l) ||
            !options.TryGetValue("width",out var w) || !int.TryParse(l,out int length) || !int.TryParse(w,out int width))
            throw new ArgumentException("Supply deck length and odd width in settings.");
        var deck = new Deck(length,width,op.Block?.ToLowerInvariant() ?? "");
        c.Rotation = Rotation(op);
        var q = Quats.IndexToQuaternion(c.Rotation);
        var cells = new HashSet<Vector3i>();
        var parts = new List<(Change piece, Vector3 offset, bool supported)>();
        float cost = 0;
        foreach (var b in deck.Blocks())
        {
            var item = VesselInspector.Resolve(b.Item.ToString());
            var offset = new Vector3(b.X,0,b.Z);
            var root = c.Position + (Vector3i)(q * offset);
            int stored = StoredRotation(item,c.Rotation);
            if (stored != c.Rotation && b.Length != 1)
                throw new ArgumentException("The installed deck beam does not support this orientation.");
            var piece = new Change
            {
                Ship = c.Ship, Grid = c.Grid, Action = "place", Item = item,
                Position = root, Rotation = stored, Cells = Footprint(item,root,stored), Step = c.Step
            };
            if (piece.Cells.Length != b.Length || piece.Cells.Any(p => !cells.Add(p)) ||
                item.ItemType != enumItemType.block || !item.ExtraSettings.StructuralComponent ||
                !item.ExtraSettings.PlaceableInPrefab || !item.ExtraSettings.CanYouPlaceOnThis(c.Grid))
                throw new ArgumentException("The installed deck items are incompatible with the expected footprint.");
            CheckUnlocked(c.Ship,item);
            if (!BuildChecks.CheckWithBlockWhetherItCanBePlaced(item,c.Grid) ||
                !BuildChecks.LongBlockInterferenceChecker(c.Grid,root,q,item,true) || !Matches(piece,null))
                throw new ArgumentException($"The deck cannot fit at {root}.");
            cost += item.GetInventoryMaterialCostWithResources();
            parts.Add((piece,offset,Supported(piece,Quats.IndexToQuaternion(stored))));
        }
        c.Cells = cells.ToArray();
        c.Step.Cells = c.Cells.Select(p => new[] { p.x,p.y,p.z }).ToArray();
        c.Step.Cost = Authority.IsFreeBuild(c.Ship) ? 0 : cost;
        c.Step.Revision = LocalRevision(c);
        CheckAuthority(c.Ship,c.Grid,c.Cells);
        if (c.Cells.Any(p => c.Grid.DecorationsRestricted.GetDecorations(p,out var ds) && ds.Count > 0))
            throw new ArgumentException("A decoration is anchored within this footprint.");

        // Native prefab placement checks each piece independently. Start at a real live support and
        // grow out in connected order, so every later beam has a path to an existing hull block.
        var placed = new HashSet<Vector3i>();
        var ordered = new List<(Change piece, Vector3 offset)>();
        while (parts.Count != 0)
        {
            int next = parts.FindIndex(p => p.supported ||
                p.piece.Cells.Any(cell => Directions.Any(d => placed.Contains(cell + d))));
            if (next < 0) throw new ArgumentException("The deck needs a compatible live support face.");
            var part = parts[next];
            placed.UnionWith(part.piece.Cells);
            ordered.Add((part.piece,part.offset));
            parts.RemoveAt(next);
        }
        c.Parts = ordered.Select(p => p.piece).ToArray();
        c.Item = c.Parts[0].Item;
        int count = c.Parts.Length;
        c.Prefab = new Blueprint(c.Ship.CreatorDetails)
        {
            blueprintName = "FtD MCP deck", GameVersion = Application.version,
            BlockIds = c.Parts.Select(p => p.Item.ComponentId.RuntimeId).ToArray(),
            BLP = ordered.Select(p => p.offset).ToArray(), BLR = new int[count], BCI = new int[count],
            BlockState = new DeadState[count], BlockData = Array.Empty<byte>(),
            BlockStringData = Array.Empty<string>(), BlockStringDataIds = Array.Empty<int>(),
            TotalBlockCount = count, AliveCount = count,
            MinCords = new Vector3(-width/2,0,0), MaxCords = new Vector3(width/2,0,length-1)
        };
        if (c.Parts.Any(p => !BuildChecks.CheckResourceCost(c.Ship.Team,c.Grid.SafeLocalToGlobal(p.Position),cost)))
        {
            c.Step.Status = "waiting_materials";
            c.Step.Message = "Insufficient materials for the complete prefab at its placement sites.";
            return c;
        }
        // A partial native placement is possible. Require a preview until all actual placements
        // are known, even when every preflight check succeeded.
        c.Step.Reversible = false;
        c.Step.Status = "ready";
        c.Step.Message = $"Deck prefab with {count} blocks. FtD may place only part of it. Undo requires an intact native history entry.";
        return c;
    }

    private static bool AppliedDeck(Change c) =>
        c.Command is PrefabCommand { Done: true } command && command.Next == null &&
        command.PlacedOnTwins.Count == 0 && command.PlacedDecorations.Count == 0 &&
        command.BlockCount == c.Parts.Length && command.PlacedBlocks.Count == c.Parts.Length &&
        new HashSet<Vector3i>(command.PlacedBlocks).SetEquals(c.Parts.Select(p => p.Position)) &&
        c.Parts.All(Applied);
}
