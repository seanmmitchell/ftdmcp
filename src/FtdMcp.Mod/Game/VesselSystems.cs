using BrilliantSkies.Blocks.Ai.WeaponControl;
using BrilliantSkies.Core.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private static object Locator(Block b) => new
    {
        Grid = GridId((AllConstruct)b.GetConstructableOrSubConstructable()), Cell = Point(b.LocalPosition),
        Item = b.item.ComponentId.Guid, Name = b.item.ComponentId.Name, b.IsAlive
    };

    private static object Weapon(ConstructableWeapon gun)
    {
        var simple = gun as WorldWarCannonBase;
        var aps = gun as AdvCannonFiringPiece;
        return new
        {
            Block = Locator(gun), Class = gun.item.Code.ClassName, gun.WeaponSlotMask,
            ManualControl = gun.IsBeingControlled(), LocalControl = gun.IsControlLocal(),
            gun.TimeSinceFired, AmmoPerSecond = gun.GetAmmoPerSec(),
            Loaded = simple?.LoadedShellCount, ApsLoaded = aps?.APSLoaded, ApsBarrelLoaded = aps?.APSBarrelLoaded,
            BarrelBlocks = aps?.Node?.BarrelBlocks?.Count, Intakes = aps?.Node?.intakes?.Count
        };
    }

    private static object Controller(AiWeaponControlBlock c)
    {
        var lwc = c as AILocalWeaponControl;
        var reasons = new List<CantFireReason>();
        lwc?.CantFireReasons?.CopyTo(reasons);
        return new
        {
            Block = Locator(c), c.LinkedUp, c.Priority, Count = c.Weapons?.Count,
            Weapons = c.Weapons?.GetEnumerator().Take(12).Select(Locator).ToArray(),
            HasTarget = lwc?.LWCHasATarget, Fired = lwc?.CantFireReasons?.FiredAny,
            Reasons = reasons.Select(x => x.ToString()).ToArray()
        };
    }

    private static object Ai(MainConstruct ship, int offset)
    {
        var store = ship.iBlockTypeStorage;
        return new
        {
            MainframeCount = store.MainframeStore.Count, ControllerCount = store.LocalWeaponControllerStore.Count,
            SensorCount = store.DetectionComponents.Count, Receivers = store.AiWirelessReceiverStore.Count,
            Transmitters = store.AiWirelessTransmitterStore.Count,
            Mainframes = store.MainframeStore.CopyToList().Skip(offset).Take(PageSize).Select(m => new
            {
                Block = Locator(m), AvailableGpp = m.AIMainframeTotalGPPFree, RequiredGpp = m.AIMainframeTotalGPPNeeded,
                TotalGpp = m.AIMainframeTotalGPP, LinkedSensors = m.Node?.DetectionComponents?.Count
            }).ToArray(),
            Sensors = store.DetectionComponents.CopyToList().Skip(offset).Take(PageSize)
                .Select(s => new { Block = Locator(s), s.LinkedUp }).ToArray(),
            Controllers = store.LocalWeaponControllerStore.CopyToList().Skip(offset).Take(PageSize).Select(Controller).ToArray()
        };
    }

    private static object Energy(MainConstruct ship, int offset)
    {
        var power = ship.PowerUsageCreationAndFuel;
        return new
        {
            FuelEngines = ship.iBlockTypeStorage.FuelEngineStore.Count,
            ElectricEngines = ship.iBlockTypeStorage.ElectricEngineStore.Count,
            power.MaxPower, FreePower = power.Power, CreatorCount = power.Creators.Count, UserCount = power.Users.Count,
            FullDrive = new DriveBudget(ship).Report(),
            Producers = power.Creators.Skip(offset).Take(PageSize).Select(p => new
            {
                Type = p.Type.ToString(), p.PotentialMaximumPower, p.PowerToCreate, p.FuelUsed, p.FuelAllocated,
                Block = p.User is Block b ? Locator(b) : null
            }).ToArray(),
            Consumers = power.Users.Skip(offset).Take(PageSize).Select(p => new
            {
                Type = p.Type.ToString(), p.IdealPower, p.PowerAllocated, p.PowerUsed,
                Block = p.User is Block b ? Locator(b) : null
            }).ToArray()
        };
    }

    private static object Drives(MainConstruct ship, int offset)
    {
        var store = ship.iBlockTypeStorage.PropulsionStore;
        int count = Math.Min(PageSize,Math.Max(0,store.Count-offset));
        var rudders = ship.iBlockTypeStorage.EntireBlockCatalogue.GetBlockListingByItemGuid(Propulsion.Rudder);
        return new
        {
            Count = store.Count, PrimaryDrive = ship.AdvStimuliiRestricted.Primary,
            Modules = Enumerable.Range(offset,count).Select(i =>
            {
                var m = store.GetBlock(i);
                var block = store.GetBlockAsBlock(i);
                var locks=new List<string>();
                return new
                {
                    Block = Locator(block), Type = m.Type.ToString(), Mode = m.AutomaticControlType.Us.ToString(), m.NeedsPower,
                    Settings=NativeEditor.VehicleSettings(block,locks),LockedSettings=locks.ToArray(),
                    Ranges=block is CommonPropulsionBlock driven ? NativeEditor.DriveRanges(driven) : null,
                    m.PlacementForceFraction, m.NominalMaxForce, m.AllowNegative, ThrustVector = Vector(m.ThrusterThrustVector),
                    AvailableThrustFraction = (block as Propeller)?.FractionOfNominalThrustCurrentlyAvailable
                };
            }).ToArray(),
            StockRudderCount = rudders?.Count ?? 0,
            StockRudders = rudders?.OfType<Rudder>().Skip(offset).Take(PageSize)
                .Select(b => new { Block = Locator(b), Command = b.RampValueReader }).ToArray()
        };
    }

    private Reply Systems(MainConstruct ship, AllConstruct grid, Request r)
    {
        string plan = r.Plan?.Trim().ToLowerInvariant() ?? "";
        var sections=VesselPlans.Sections(r.Query);
        bool Include(string key) => sections.Contains("all") || sections.Contains(key);
        var trial = Include("trial") || plan is "baseline" or "compare" or "stability" or "reset"
            ? Observe(ship,plan) : null;
        var window = trial?.Window() ?? new VesselWindow();
        var inventory = ship.iBlockTypeStorage;
        var ops = Recipe(ship,grid,r,plan,window,out var guidance);
        if (ops != null && (r.Requirements != null || r.Brief != null))
        {
            foreach (var op in ops)
            {
                var item = Resolve(op.Block!);
                var p = op.Cell;
                var cells = NativeEditor.Footprint(item,new Vector3i(p[0],p[1],p[2]),op.Rotation??0).Select(Point).ToArray();
                var conflict = Authority.ConstraintDenied(ship,r.Requirements,op,cells) ??
                    Authority.BriefConflict(ship,r.Brief,op,cells);
                if (conflict == null) continue;
                guidance = conflict;
                ops = null;
                break;
            }
        }
        int total=0;
        void Count(int n) => total=Math.Max(total,n);
        var result=new Dictionary<string,object?>
        {
            ["ShipId"]=r.ShipId, ["Grid"]=GridId(grid), ["MainBlocks"]=ship.AllBasicsRestricted.GetNumberAliveBlocks(),
            ["TotalBlocks"]=ship.AllBasicsRestricted.GetNumberAliveBlocksIncludingSubConstructables(),
            ["Plan"]=plan, ["Guidance"]=guidance, ["Gaps"]=Gaps(ship)
        };
        if (Include("children"))
        {
            var children = ship.AllBasicsRestricted.AllSubconstructsBelowUs.Where(g => g != null && !g.Destroyed).ToList();
            Count(children.Count);
            result["ChildCount"]=children.Count;
            result["TurretCount"]=children.Count(c=>c.ActiveBlock is Turrets);
            result["Children"]=children.Skip(r.Offset).Take(PageSize).Select(c => new
            {
                Grid = GridId(c), Parent = GridId(c.Parent), Type = c.GetSubConstructableType().ToString(),
                ParentCell = Point(c.SpawnedLocalPosition), Active = c.ActiveBlock == null ? null : Locator(c.ActiveBlock),
                Alive = c.AllBasicsRestricted.GetNumberAliveBlocks(),
                DirectWeapons = c.WeaponryRestricted.Weapons.Count(w => w != null && !(w is Turrets))
            }).ToArray();
        }
        if (Include("weapons"))
        {
            var weapons=ship.MainWeaponsRestricted.GetAllWeapons().Where(w=>w!=null && w is not Turrets).ToList();
            Count(weapons.Count);
            result["WeaponCount"]=weapons.Count;
            result["Weapons"]=weapons.Skip(r.Offset).Take(PageSize).Select(Weapon).ToArray();
            result["AmmunitionControllers"]=inventory.AllAmmoControllersStore.Count;
        }
        if (Include("helms"))
        {
            var helms=inventory.ControllerStore.CopyToList().OfType<VehicleController>().ToList();
            Count(helms.Count);
            result["Helms"]=helms.Skip(r.Offset).Take(PageSize)
                .Select(b=>new { Block=Locator(b), Settings=NativeEditor.VehicleSettings(b,null) }).ToArray();
        }
        if (Include("ai"))
        {
            Count(inventory.DetectionComponents.Count);
            Count(inventory.MainframeStore.Count);
            Count(inventory.LocalWeaponControllerStore.Count);
            result["Ai"]=Ai(ship,r.Offset);
        }
        if (Include("power"))
        {
            Count(ship.PowerUsageCreationAndFuel.Users.Count);
            Count(ship.PowerUsageCreationAndFuel.Creators.Count);
            result["Power"]=Energy(ship,r.Offset);
        }
        if (Include("propulsion"))
        {
            Count(inventory.PropulsionStore.Count);
            Count(inventory.EntireBlockCatalogue.GetBlockListingByItemGuid(Propulsion.Rudder)?.Count??0);
            result["Propulsion"]=Drives(ship,r.Offset);
        }
        if (Include("resources")) result["Resources"]=Resources(ship,grid.SafePosition);
        if (trial!=null) result["Trial"]=Motion(ship,trial,window);
        return Data("Read-only observations. Counts alone do not establish readiness. Suggested steps require a separate edit review.",
            result,Next(r.Offset,total),ops);
    }
}
