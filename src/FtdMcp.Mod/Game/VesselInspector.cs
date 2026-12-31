using System.Globalization;
using BrilliantSkies.Blocks.Ai.WeaponControl;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.DataManagement.Vars;
using BrilliantSkies.Modding;
using BrilliantSkies.Modding.Containers;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace FtdMcp.Mod;

// Game objects stay on the game thread. Only bounded pages of scalar values cross the bridge.
internal sealed partial class VesselInspector
{
    private const int PageSize = 24;
    private static ModificationComponentContainerItem Items => Configured.i.Get<ModificationComponentContainerItem>();

    internal static AllConstruct Grid(MainConstruct ship, string? grid)
    {
        if (string.IsNullOrEmpty(grid) || grid == "main") return ship;
        if (int.TryParse(grid, out int id) && id >= 0)
            foreach (var child in ship.AllSubConstructsPerIndex)
                if (child != null && !child.Destroyed && child.PersistentSubConstructIndex == id) return child;
        throw new ArgumentException("Grid unavailable. Use main or a current child grid ID from inspect_systems.");
    }

    private static string GridId(AllConstruct grid) => grid.IsMain ? "main" : grid.PersistentSubConstructIndex.ToString();
    private static int[] Point(Vector3i p) => new[] { p.x, p.y, p.z };
    private static double[] Vector(Vector3 p) => new[] { Round(p.x), Round(p.y), Round(p.z) };
    private static double Round(double v) => Math.Round(v, 3);
    private static string Title(ItemDefinition item) => item.GetInventoryName() ?? item.ComponentId.Name;
    private static bool Listed(ItemDefinition item) => item != null && item.ComponentId is not null &&
        item.ComponentId.Guid != Guid.Empty && item.ItemType is enumItemType.block or enumItemType.subconstructable;

    private sealed class BlockIndex
    {
        public readonly List<ItemDefinition> Source;
        public readonly int Count;
        public readonly Dictionary<string,ItemDefinition?> Names = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<Guid,string> Text = new();
        public readonly List<ItemDefinition> Entries;

        public BlockIndex(List<ItemDefinition> items)
        {
            Source = items;
            Count = items.Count;
            Entries = items.Where(Listed).OrderBy(i => i.ComponentId.Name,StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.ComponentId.Guid).ToList();
            foreach (var i in Entries)
            {
                var names = new List<string?> { i.ComponentId.Name, Title(i), i.DisplayName?.ScrapableEnglish,
                    i.InventoryNameOverride?.ScrapableEnglish };
                if (i.ComponentId.Guid == VesselPlans.Twin)
                    names.AddRange(new[] { "40mm Twin AA Gun","Twin 40mm Mk-H","twin aa","twin_aa" });
                foreach (var name in names)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    Names[name!] = Names.TryGetValue(name!,out var prior) && !ReferenceEquals(prior,i) ? null : i;
                }
                Text[i.ComponentId.Guid] = string.Join(" ",names) +
                    $" {i.ComponentId.Guid} {i.Code?.ClassName} {i.InventoryTabOrVariantId?.Reference?.Name} {i.Description?.ScrapableEnglish}";
            }
        }
    }

    private static BlockIndex? index;
    private static BlockIndex Index
    {
        get
        {
            var items = Items.Components;
            if (index == null || !ReferenceEquals(index.Source,items) || index.Count != items.Count)
                index = new BlockIndex(items);
            return index;
        }
    }

    internal static ItemDefinition Resolve(string query)
    {
        query = query?.Trim() ?? "";
        if (Guid.TryParse(query, out var id))
        {
            var item = Items.Find(id);
            if (item != null && item.ComponentId.Guid == id) return item;
        }
        else if (query.Length > 0 && Index.Names.TryGetValue(query,out var exact))
        {
            return exact ?? throw new ArgumentException("Multiple blocks have that name. Use a GUID from search_blocks.");
        }
        throw new ArgumentException("Block unavailable. Use search_blocks to get an installed GUID or exact name.");
    }

    private static bool Matches(ItemDefinition item, string[] terms)
    {
        if (terms.Length == 0) return true;
        if (!Index.Text.TryGetValue(item.ComponentId.Guid,out string? searchable)) searchable = item.ComponentId.Name;
        return terms.All(t => searchable.IndexOf(t,StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private static string[] Terms(string? query)
    {
        if (query == null) return Array.Empty<string>();
        if (query.Length > 120) throw new ArgumentException("Use a block name or GUID of at most 120 characters.");
        return query.Split(new[] { ' ','\t' },StringSplitOptions.RemoveEmptyEntries);
    }

    private static object Definition(ItemDefinition i)
    {
        var s = i.SizeInfo;
        var a = i.AttachDirections;
        var d = i.SupportDirections;
        return new
        {
            Guid = i.ComponentId.Guid, Name = i.ComponentId.Name, Inventory = Title(i),
            Description = i.Description?.ScrapableEnglish is string text && text.Length > 480 ? text.Substring(0,480) : i.Description?.ScrapableEnglish,
            TabOrVariant = i.InventoryTabOrVariantId?.Reference?.Name, Class = i.Code?.ClassName,
            Kind = i.ItemType.ToString(), i.DisplayOnInventory, BaseMaterials = i.Cost.Material, i.Weight,
            i.Health, i.ArmourClass, Size = Point(s.Dimensions), Negative = Point(s.SizeNeg),
            Positive = Point(s.SizePos), Cells = s.ArrayPositionsUsed,
            Attach = new { a.Up,a.Down,a.Left,a.Right,a.Forwards,a.Back },
            Support = new { d.Up,d.Down,d.Left,d.Right,d.Forwards,d.Back },
            i.ExtraSettings.PlaceableOnVehicle, ChildGrid = i.ExtraSettings.PlaceableOnSubConstructable.ToString(),
            i.ExtraSettings.WaterTight
        };
    }

    private static Reply Data(string message, object result, int? next = null, EditOp[]? ops = null) =>
        new() { Ok = true, Message = message, DataJson = JsonConvert.SerializeObject(result), NextOffset = next, Suggested = ops };

    private static int? Next(int offset, int count) => offset < count - PageSize ? offset + PageSize : null;

    private static Reply Search(Request request)
    {
        var terms = Terms(request.Query);
        var entries = Index;
        var found = entries.Entries.Where(i => terms.All(t => entries.Text[i.ComponentId.Guid]
            .IndexOf(t,StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        return Data("Installed definitions. Attachment faces and extents are local to each unrotated block.",
            new { Total = found.Count, Blocks = found.Skip(request.Offset).Take(PageSize).Select(Definition).ToArray() },
            Next(request.Offset,found.Count));
    }

    // Settings round-trip through EditOp.Settings as invariant strings. The native adapter
    // still checks current locks and ranges immediately before applying a change.
    private static Dictionary<string,string> Settings(Block b, List<string> locked, Dictionary<string,SettingMeta>? meta=null)
    {
        var values = new Dictionary<string,string>();
        void Read<T>(string name, Var<T>? variable)
        {
            if (variable == null) return;
            values[name] = Convert.ToString(variable.Us,CultureInfo.InvariantCulture) ?? "";
            if (meta!=null) meta[name]=SettingMeta.Read(variable);
            if (variable.Locked) locked.Add(name);
        }
        if (b.item.ExtraSettings.UseCustomName) Read("name",b.IdSet?.Name);
        if (b is ConstructableWeapon w && w.WeaponData != null)
        {
            Read("weaponSlotMask",w.WeaponData.WeaponSlotMask);
            Read("requiredAccuracy",w.WeaponData.RequiredAccuracy);
            Read("firingDelay",w.WeaponData.FiringDelay);
        }
        if (b is Turret360Precision t && t.TurretData != null)
        {
            Read("idleAzimuth",t.TurretData.IdleAzimuth);
            Read("idleElevation",t.TurretData.IdleElevation);
            Read("rotationSpeedLimit",t.TurretData.RotationSpeedLimitation);
            Read("lockAzimuth",t.TurretData.LockAzimuth);
            Read("lockElevation",t.TurretData.LockElevation);
        }
        if (b is WorldWarCannonBase gun && gun.SWData != null)
        {
            Read("idleAzimuth",gun.SWData.IdleAzimuth);
            Read("idleElevation",gun.SWData.IdleElevation);
        }
        if (b is PIDGP pid && pid.Data != null)
        {
            Read("pidInput",pid.Data.InputType);
            Read("pidOutput",pid.Data.OutputType);
            if (pid.Controller != null)
            {
                Read("pidMode",pid.Controller.Type);
                Read("pidGain",pid.Controller.Pid.kP);
                Read("pidIntegral",pid.Controller.Pid.kI);
                Read("pidDerivative",pid.Controller.Pid.kD);
                Read("pidSetPoint",pid.Controller.FakeSetPoint);
                Read("pidOverride",pid.Controller.FakeSetPointInUse);
            }
        }
        if (b is AiWeaponControlBlock a && a.Data != null)
        {
            Read("priority",a.Data.Priority);
            Read("maximumFireRate",a.Data.MaximumFireRate);
        }
        foreach (var field in NativeEditor.CombatSettings(b,locked,meta)) values[field.Key]=field.Value;
        foreach (var field in NativeEditor.VehicleSettings(b,locked,meta)) values[field.Key]=field.Value;
        return values;
    }

    private static object BlockInfo(Block b,string? revision=null,string? state=null,
        Dictionary<string,string>? settings=null,List<string>? locked=null)
    {
        var item = b.item;
        locked??=new List<string>();
        return new
        {
            Guid = item.ComponentId.Guid, Name = item.ComponentId.Name, Class = item.Code?.ClassName,
            Cell = Point(b.LocalPosition), Rotation = Quats.QuaternionToIndex(b.LocalRotation),
            Forward = Point(b.LocalForward), Up = Point(b.LocalUp), MainCell = Vector(b.LocalPositionInMainConstruct),
            Cells = b.LocalPositionsCount, Occupied = b.LocalPositions.Take(Math.Min(64,b.LocalPositionsCount)).Select(Point).ToArray(),
            b.IsAlive, b.CurrentHealth, b.MaximumHealth, BlockRevision = revision??NativeEditor.BlockRevision(b),
            Color=b.color, ExpectedBlock=NativeEditor.AssemblyRevision(b,state), Settings = settings??Settings(b,locked), LockedSettings = locked
        };
    }

    private static object Resources(MainConstruct ship, Vector3 position)
    {
        var material = ship.GetForce()?.Material;
        var ammo = ship.StorageRestricted.Ammo;
        var fuel = ship.StorageRestricted.Fuel;
        return new
        {
            FreeBuild = Authority.IsFreeBuild(ship), AccessibleMaterials = Authority.MaterialsAt(ship,position),
            Materials = material != null && !double.IsInfinity(material.Quantity) ? material.Quantity : (double?)null,
            MaximumMaterials = material?.Maximum,
            AmmoAvailable = ammo.CheckQuantity(), AmmoAccessMaterials = ammo.Cap.Capacity,
            MaxAmmoAccessMaterials = ammo.Cap.MaxCapacity, FuelAvailable = fuel.CheckQuantity(),
            FuelAccessMaterials = fuel.Cap.Capacity, MaxFuelAccessMaterials = fuel.Cap.MaxCapacity
        };
    }

    public Reply Read(MainConstruct? ship, Request request)
    {
        if (request.Offset < 0) return Reply.Fail("Use a nonnegative offset.");
        if (request.Action == "search_blocks") return Search(request);
        if (request.Action == "describe_block") return DescribeBlock(ship,request);
        if (ship == null || ship.Destroyed) return Reply.Fail("Select a live team ship.");
        if (request.Action=="region_map") return RegionMap(ship,request);
        if (request.Action is "inspect_selection" or "refine_selection" or "release_selection")
            return SelectionTool(ship,request);
        if (request.Action=="inspect_geometry" && request.SelectionId!=null && request.Grid==null)
        {
            var selected=Selection(ship,request.ShipId,request.SelectionId);
            if (selected.Grid!="all") request.Grid=selected.Grid;
        }
        var grid = Grid(ship, request.Grid);
        switch (request.Action)
        {
            case "configure_vehicle": case "fit_propulsion": return VehicleTools(ship,grid,request);
            case "inspect_geometry": case "fair_hull": return GeometryTools(ship,grid,request);
            case "move_assembly": case "replace_assembly": case "mirror_edit":
            case "capture_assembly": case "list_assemblies": case "stamp_assembly": return AssemblyTools(ship,grid,request);
            case "inspect_damage": case "assess_repair": case "restore_design": case "watch_ship":
            case "commission_ship": return Engineering(ship,grid,request);
            case "inspect_missiles": return Missiles(ship,grid,request);
            case "inspect_aps": return Aps(ship,grid,request);
            case "inspect_ai": return Intelligence(ship,grid,request);
            case "check_weapons": return Connections(ship,request);
            case "combat_telemetry": return Combat(ship,grid,request);
        }
        if (request.Action == "inspect_region") return Region(grid,request);
        if (request.Action == "find_mounts") return Mounts(ship,grid,request);
        if (request.Action == "list_resources")
        {
            var p = request.Cell == null ? new int[3] : VesselPlans.Cell(request.Cell);
            var position = grid.AllBasicsRestricted.LocalToGlobal(new Vector3(p[0],p[1],p[2]));
            return Data("Ammo and fuel draw from shared materials. Access limits can be lower than total storage.",
                new { Grid = GridId(grid), Cell = p, Resources = Resources(ship,position), Gaps = Gaps(ship),
                    Energy = Energy(ship,request.Offset), Forecast = Forecast(ship,request) });
        }
        return request.Action == "inspect_systems" ? Systems(ship,grid,request) : Reply.Fail("Unknown inspection.");
    }
}
