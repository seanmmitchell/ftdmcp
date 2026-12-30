using BrilliantSkies.Core;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Headers;
using BrilliantSkies.Ftd.Planets.Instances.Resources;
using FtdMcp.Core;
using NetInfrastructure;
using UnityEngine;

namespace FtdMcp.Mod;

// Read the local seat, server role and live construct on the game thread. No client-supplied
// player, team, position in the world, material balance or network ID grants permission.
internal sealed class Authority
{
    private InstanceSpecification? instance;
    private object? player;
    private IConnectionData? connection;
    private uint connectionId;
    private int team;
    private string actor = "";

    internal string Actor
    {
        get
        {
            var current = InstanceSpecification.i;
            var local = StaticPlayers.localPlayer;
            var peer = Net.IsConnected ? NetSys.System?.MyConnection : null;
            if (current == null || local == null || !GAME_STATE.HasTeam ||
                (Net.IsConnected && !Live(peer)))
            {
                Reset();
                return "";
            }
            int faction = GAME_STATE.MyTeam.Id;
            uint id = peer?.UniqueId ?? 0;
            if (!ReferenceEquals(instance,current) || !ReferenceEquals(local,player) ||
                !ReferenceEquals(connection,peer) || team != faction || connectionId != id)
            {
                instance = current;
                player = local;
                connection = peer;
                team = faction;
                connectionId = id;
                actor = Guid.NewGuid().ToString("N");
            }
            return actor;
        }
    }

    internal void Reset()
    {
        instance = null;
        player = null;
        connection = null;
        actor = "";
    }

    private static bool Live(IConnectionData? peer) =>
        peer != null && peer.IsMine && peer.IsValid && peer.IsStillAround;

    internal static string? DeniedForShip(MainConstruct ship)
    {
        var header = InstanceSpecification.i?.Header;
        var settings = header?.CommonSettings;
        if (header == null || settings == null || !(header.IsSinglePlayerDesigner ||
            (header.IsMultiplayerMap && settings.DesignerOptions is DesignerOptions.MultiplayerDesigner or DesignerOptions.FullDesigner)))
            return "Live editing requires a Designer session.";
        if (settings.BuildModeRules != BuildModeRules.Enabled)
            return "Building is disabled by the game rules.";
        // FtD 4.4.5 guest ApplyClient has no correlated execution result. A matching
        // replicated block could have been placed by another player during the request.
        if (Net.IsClient) return "Ask the Designer host to apply this edit. Guest commands lack a verified host receipt.";
        if (header.IsMultiplayerMap && (!Net.IsServer || !Live(NetSys.System?.MyConnection)))
            return "The multiplayer host is unavailable.";
        if (StaticPlayers.localPlayer == null || cBuild.GetSingleton() == null || !GAME_STATE.HasTeam)
            return "The local player and build controls must be available.";
        var force = ship?.GetForce();
        if (ship == null || ship.Destroyed || ship.IsScrapping || force == null || !force.IsInPlay ||
            !ReferenceEquals(force.C,ship) || !ReferenceEquals(ForceManager.Instance?.GetForceByID(force.Id),force))
            return "The selected ship is no longer in play.";
        if (ship.Team != GAME_STATE.MyTeam || force.FactionId != GAME_STATE.MyTeam)
            return "Only a live ship on your team can be edited.";
        if (header.IsMultiplayerMap && (ship.NetworkIdentity?.IsValid != true ||
            ship.NetworkIdentity.IdentityId?.IsDefault != false))
            return "The ship is waiting for a network identity.";
        // cBuild.CanBuildBlocks queries the cursor's current ship. Ask the intended ship instead.
        if (ship.GetBoardSection()?.CanBuildBlocks(GAME_STATE.MyTeam,null!) == false)
            return "The map does not allow building on this ship here.";
        return null;
    }

    internal static string? DeniedAt(MainConstruct ship, Vector3 worldPosition)
    {
        string? denied = DeniedForShip(ship);
        if (denied != null) return denied;
        if (!Finite(worldPosition)) return "No valid world position for this edit.";
        if (InstanceSpecification.i.Header.IsSinglePlayerDesigner) return null;
        // Match the 4.4.5 single-block proximity rule without moving the human's marker.
        foreach (var other in StaticConstructablesManager.Constructables)
            if (other != null && !other.Destroyed && other.GetTeam() != GAME_STATE.MyTeam &&
                other.AABB.Contains(worldPosition,75f))
                return "Building is blocked within 75 m of another team's vehicle.";
        return null;
    }

    private static bool Finite(Vector3 p) => !float.IsNaN(p.sqrMagnitude) && !float.IsInfinity(p.sqrMagnitude);

    // TeamResourceStore.SetResourcesInfinite assigns +Infinity. A ship's own
    // ResourcesAreNotUsedUp switch controls consumption, not construction costs.
    internal static bool IsFreeBuild(MainConstruct ship) =>
        ResourceManager.GetResourceStore(ship.Team)?.iMaterial is IResourcePacket balance &&
        double.IsPositiveInfinity(balance.Quantity);

    internal static double? MaterialsAt(MainConstruct ship, Vector3 worldPosition)
    {
        if (!Finite(worldPosition)) return null;
        // Same eligible nearby stores plus team store as BuildChecks.CheckResourceCost.
        // This is a point-in-time reading only. The native command owns any charge.
        var stores = new ResourceStoreGroup().CalculateForGameWorldPosition(ship.Team,worldPosition,false);
        double amount = stores.iMaterial.Quantity;
        return amount >= 0 && !double.IsInfinity(amount) ? amount : (double?)null;
    }

    internal static double? Available(MainConstruct ship, EditOp op, AllConstruct? target)
    {
        if (target == null || target.Destroyed || !ReferenceEquals(target.Main,ship)) return null;
        var p = VesselPlans.Cell(op.Cell);
        return MaterialsAt(ship,target.AllBasicsRestricted.LocalToGlobal(new Vector3(p[0],p[1],p[2])));
    }

    internal static string? BriefConflict(MainConstruct ship,DesignBrief? brief,EditOp op,int[][] cells)
    {
        if (brief?.LockedDrives?.Any(d=>d.At(op.Grid,op.Cell))==true)
            return "The design brief locks this drive. Change the brief explicitly before editing it.";
        if (brief==null || !op.IsMainGrid()) return null;
        return brief.Obstructs(op,cells) ? "A reserved passage cell must stay clear." :
            ConstraintDenied(ship,brief.Limits,op,cells);
    }

    internal static bool Pump(BrilliantSkies.Modding.Types.ItemDefinition item) =>
        item.ComponentId.Guid==ShipRequirements.Pump || item.Code?.ClassName is "AirPump" or "HeliumPump";

    // Evaluate again just before each dispatch. Earlier steps or a human builder may have
    // changed these limits since preview. Native replacement/rotation requires an identical footprint.
    internal static string? ConstraintDenied(MainConstruct ship, ShipRequirements? limits, EditOp op, int[][] cells)
    {
        if (limits == null) return null;
        if (limits.FixedLength < 1 || limits.FixedBeam < 1 || limits.MaxPumps < 0 || limits.MinPadDiameter < 1)
            return "A dimension must be positive and a pump limit cannot be negative.";
        if (limits.MinPadDiameter.HasValue)
            return "Live ships have no verified pad boundaries. Minimum pad diameter cannot be guaranteed.";
        if (limits.FixedLength == null && limits.FixedBeam == null && limits.MaxPumps == null) return null;
        if (!op.IsMainGrid())
            return "Cannot prove main-hull requirements for a moving child grid.";
        if (cells == null || cells.Length == 0 || cells.Any(c => c == null || c.Length != 3))
            return "The block footprint is unavailable for checking requirements.";

        var basics = ship.AllBasicsRestricted;
        if (limits.FixedLength.HasValue || limits.FixedBeam.HasValue)
        {
            var lo = basics.GetMin();
            var hi = basics.GetMax();
            bool Preserved(int axis, int min, int max, int? expected)
            {
                if (!expected.HasValue) return true;
                if (max - min + 1 != expected.Value) return false;
                // Removing an edge support may shrink the envelope. Do not scan a whole
                // ship or speculate about the resulting shape on the render thread.
                return cells.All(p => p[axis] >= min && p[axis] <= max &&
                    (op.Action != "remove" || (p[axis] != min && p[axis] != max)));
            }
            if (!Preserved(2,lo.z,hi.z,limits.FixedLength)) return "Cannot preserve the requested overall length.";
            if (!Preserved(0,lo.x,hi.x,limits.FixedBeam)) return "Cannot preserve the requested overall beam.";
        }

        if (limits.MaxPumps is int maximum)
        {
            int pumps = ship.iBlockTypeStorage.AirPumpStore.Count;
            if (op.Action is "replace" or "remove")
            {
                var p = VesselPlans.Cell(op.Cell);
                if (basics.GetBlockViaLocalPosition(p[0],p[1],p[2]) is AirPump) pumps--;
            }
            if (op.Action is "place" or "replace")
            {
                var item = VesselInspector.Resolve(op.Block ?? "");
                if (Pump(item)) pumps++;
            }
            if (pumps > maximum) return $"This edit would exceed the limit of {maximum} pumps.";
        }
        return null;
    }
}
