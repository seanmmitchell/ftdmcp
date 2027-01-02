using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Modding;
using BrilliantSkies.Modding.Containers;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

// The game owns placement, permissions, mirrors, replication and undo. This class never writes a grid.
internal sealed partial class Designer : IDesigner, IDisposable, ILiveDesigner, ILivePort
{
    private cBuild? build;
    private AllConstruct? ship;
    private Matrix4x4 world;
    private Vector3Int origin, right, forward;
    private SavedSubObject? armed;
    private readonly PreviewMesh ghost = new();
    private readonly Shipyard yard = new();
    public bool DesignerAvailable => yard.Active;
    private readonly FleetDirectory directory = new();
    private string? waterTarget;
    private Deck? shown;
    public string? Target { get; private set; }
    private string marker = "";
    // Sample on a bridge request only. Do not scan an unselected vessel or poll the fleet every frame.
    public string Marker
    {
        get
        {
            if (ship is not MainConstruct selected || !GAME_STATE.HasTeam || selected.Team != GAME_STATE.MyTeam)
                return marker;
            try
            {
                var inventory = selected.iBlockTypeStorage;
                var power = selected.PowerUsageCreationAndFuelRestricted;
                var material = selected.GetForce()?.Material;
                string supply = material == null ? "" : $", materials {material.Quantity:0}/{material.Maximum:0}";
                return marker + $" | {selected.GetBlueprintName()}, {selected.AllBasicsRestricted.GetNumberAliveBlocks()} blocks" +
                    $", roll {selected.Roll:0.0} degrees, pitch {selected.Pitch:0.0} degrees, speed {selected.Velocity.magnitude:0.0} m/s" +
                    $", fuel engines {inventory.FuelEngineStore.Count}, max power {power.MaxPower:0}, controllers {inventory.ControllerStore.Count}" +
                    $", chairs {inventory.ChairStore.Count}, propulsion modules {inventory.PropulsionStore.Count}" + supply;
            }
            catch (Exception) { return marker + " | Ship readings unavailable during a construct change."; }
        }
    }
    public bool IsArmed => armed != null && build != null &&
        build.BuildingWith.Mode == BuildingWithMode.Prefab && ReferenceEquals(build.BuildingWith.Prefab, armed);

    // Sample the same frame of reference used by native prefab placement. Allow the ship to move.
    public void Track()
    {
        if (yard.UpdateContext())
        {
            waterTarget = null;
            ResetLive();
            directory.Reset();
        }
        directory.Sample();
        if (yard.Active) TickLive();
        var current = cBuild.GetSingleton();
        if (current == null || current.buildMode != enumBuildMode.active || current.buildMarker == null ||
            current.GetC() is not AllConstruct selected)
        {
            if (current != null && ReferenceEquals(current, build) && IsArmed)
                current.SetBlockToPlace(null!);
            armed = null;
            build = null;
            if (ship != null) waterTarget = null;
            Target = yard.Active ? waterTarget ??= Guid.NewGuid().ToString("N") : null;
            marker = yard.Active ? "Designer | aim across open water to preview a ship" : "";
            ship = null;
            return;
        }
        if (armed != null && (!ReferenceEquals(current, build) || !ReferenceEquals(selected, ship)))
        {
            if (ReferenceEquals(current, build) && IsArmed) current.SetBlockToPlace(null!);
            armed = null;
        }
        build = current;
        world = current.GetBuildMarkerTransform().localToWorldMatrix *
                Matrix4x4.Rotate(current.GetBuildMarkerLocalRotation());
        var local = selected.myTransform.worldToLocalMatrix * world;
        var pos = Vector3Int.RoundToInt(current.GetBuildMarkerLocalPosition());
        var r = Vector3Int.RoundToInt(local.MultiplyVector(Vector3.right));
        var f = Vector3Int.RoundToInt(local.MultiplyVector(Vector3.forward));
        if (Target == null || !ReferenceEquals(selected, ship) || pos != origin || r != right || f != forward)
        {
            Target = Guid.NewGuid().ToString("N");
            origin = pos;
            right = r;
            forward = f;
            ship = selected;
            marker = $"Local cell {origin}, forward {forward}, right {right}";
        }
        if (!IsArmed) armed = null;
    }

    private bool Occupied(Vector3Int p) =>
        ship!.AllBasics.GetBlockViaLocalPosition(new Vector3i(p.x, p.y, p.z)) != null;

    public string? Check(Deck deck)
    {
        if (ship == null || Target == null) return "Press B on the ship and aim at an empty cell beside the deck.";
        if (forward.sqrMagnitude != 1 || right.sqrMagnitude != 1 || Vector3.Dot(right, forward) != 0)
            return "Align the build marker to the grid.";
        bool attached = false;
        foreach (var (x, z) in deck.Cells())
        {
            var p = origin + right * x + forward * z;
            if (Occupied(p)) return $"Cell {p} is occupied.";
            attached = attached || Occupied(p + Vector3Int.up) || Occupied(p + Vector3Int.down) ||
                Occupied(p + Vector3Int.left) || Occupied(p + Vector3Int.right) ||
                Occupied(p + Vector3Int.forward) || Occupied(p + Vector3Int.back);
        }
        return attached ? null : "Move the marker next to a block on the ship.";
    }

    public void Show(Deck? deck)
    {
        if (IsArmed) build!.SetBlockToPlace(null!);
        armed = null;
        shown = deck;
    }

    public void Draw()
    {
        yard.Draw();
        if (yard.Active) DrawLive();
        if (shown != null) ghost.Draw(world, shown);
    }

    public Reply Place(Deck deck)
    {
        if (build == null || ship == null) return Reply.Fail("Build mode ended.");
        string? conflict = Check(deck);
        if (conflict != null) return Reply.Fail(conflict);
        var blocks = deck.Blocks().ToArray();
        var items = Configured.i.Get<ModificationComponentContainerItem>();
        var ids = blocks.Select(block =>
        {
            var definition = items.Find(block.Item) ?? throw new InvalidOperationException("Missing vanilla beam or block.");
            return definition.ComponentId.RuntimeId;
        }).ToArray();
        var n = blocks.Length;
        var blueprint = new Blueprint(ship.CreatorDetails)
        {
            blueprintName = "FtD MCP deck",
            GameVersion = Application.version,
            BlockIds = ids,
            BLP = blocks.Select(b => new Vector3(b.X, 0, b.Z)).ToArray(),
            BCI = new int[n],
            BlockState = new DeadState[n],
            BlockData = Array.Empty<byte>(),
            AliveCount = n,
            TotalBlockCount = n,
            MinCords = Vector3.zero,
            MaxCords = new Vector3(deck.Width, 1, deck.Length)
        };
        blueprint.BLR = new int[n];
        var prefab = new SavedSubObject(blueprint);
        build.SetLoadPrefab(prefab);
        armed = prefab;
        return IsArmed
            ? Reply.Success("Prefab ready. Check the game preview and click to place.")
            : Reply.Fail("Designer did not select the prefab. Check the build cursor.");
    }

    public Reply Undo() => Reply.Fail("Use native undo (Ctrl+Z) in Designer. Check the last action is yours.");
    public Reply Fleet(Request request)
    {
        if (!yard.Active) return Reply.Fail("Open Designer to manage the fleet.");
        if (IsArmed && request.Action is "edit_ship" or "focus")
            return Reply.Fail("Cancel the active prefab before switching ships.");
        var result = directory.Execute(request,ship?.Main);
        if (request.Action == "edit_ship")
        {
            Track();
            if (result.Ok && (ship == null || (request.Cell is { Length: 3 } p &&
                (origin.x != p[0] || origin.y != p[1] || origin.z != p[2]))))
                return Reply.Fail("Designer has not reached the requested cell. Inspect the marker again.");
        }
        return result;
    }
    public ShipDraft Import(ShipOrder order)
    {
        if (!yard.Active) throw new ArgumentException("Open Designer to preview a copy.");
        return directory.Import(order);
    }
    public IEnumerable<string> UsedNames() => directory.UsedNames();
    public void ShowShip(ShipDraft? draft) => yard.Show(draft);
    public Reply Spawn(ShipDraft draft) => directory.Submit(yard,draft);
    public void Dispose()
    {
        ResetLive();
        ghost.Dispose();
        yard.Dispose();
    }
}
