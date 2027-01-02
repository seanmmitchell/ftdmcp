using BrilliantSkies.Core.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private static string[] Gaps(MainConstruct ship)
    {
        var store = ship.iBlockTypeStorage;
        var notes = new List<string>();
        if (store.PropulsionStore.Count == 0) notes.Add("No propulsion module reported.");
        if (store.FuelEngineStore.Count > 0 && ship.StorageRestricted.Fuel.CheckQuantity() <= 0)
            notes.Add("Check materials and fuel access before testing engine output.");
        if (ship.PowerUsageCreationAndFuelRestricted.MaxPower <= 0) notes.Add("No engine power reported. Check the connected engine components.");
        if (ship.StorageRestricted.Ammo.CheckQuantity() <= 0) notes.Add("No accessible ammunition reported. Check materials and ammo access.");
        if (store.MainframeStore.Count == 0) notes.Add("No mainframe reported. Test weapons manually or plan AI.");
        if (store.DetectionComponents.Count == 0) notes.Add("No onboard detection components reported. Check shared detection and Designer settings.");
        if (store.MainframeStore.CopyToList().Any(m => m.AIMainframeTotalGPPFree < 0)) notes.Add("Insufficient AI processing capacity.");
        if (store.LocalWeaponControllerStore.CopyToList().Any(c => !c.LinkedUp || c.Weapons?.Count == 0))
            notes.Add("Check disconnected weapon controllers, wireless channels and weapon distance.");
        if (store.SimpleCannonStore.Count > 0 && store.LocalWeaponControllerStore.Count == 0)
            notes.Add("Simple gun installed without a local weapon controller. Test manual aim and reload.");
        return notes.ToArray();
    }

    private const int ForecastLimit=256;

    private static object? Forecast(MainConstruct ship, Request r)
    {
        if (r.Operations == null || r.Operations.Length == 0) return null;
        if (r.Operations.Length > ForecastLimit) throw new ArgumentException($"Forecast up to {ForecastLimit} operations at once.");
        double total = 0;
        int guns = 0, other = 0;
        var demand = new DriveBudget(ship);
        bool free = Authority.IsFreeBuild(ship);
        var balances = new Dictionary<(AllConstruct,int,int,int),double?>();
        var beamCosts = new Dictionary<Guid,double>();
        double? available = null;
        var costs = new List<object>();
        foreach (var op in r.Operations)
        {
            if (op == null) throw new ArgumentException("Each forecast step requires an operation.");
            var p = VesselPlans.Cell(op.Cell);
            bool futureGrid = op.Grid?.StartsWith("@",StringComparison.Ordinal) == true;
            var grid = futureGrid ? null : Grid(ship,op.Grid);
            double cost = 0;
            int diameter=0;
            if (op.Action == "prefab")
            {
                if (op.Settings is not { Count: 2 } options || !options.TryGetValue("length",out var l) ||
                    !options.TryGetValue("width",out var w) || !int.TryParse(l,out int length) || !int.TryParse(w,out int width))
                    throw new ArgumentException("Supply deck length and odd width in settings.");
                var deck = new Deck(length,width,op.Block?.ToLowerInvariant() ?? "");
                foreach (var beam in deck.Blocks())
                {
                    if (!beamCosts.TryGetValue(beam.Item,out var price))
                        beamCosts[beam.Item] = price = Resolve(beam.Item.ToString()).GetInventoryMaterialCostWithResources();
                    cost += price;
                }
            }
            else if (op.Action is "place" or "replace" or "rotate")
            {
                var item = op.Action == "rotate" ?
                    grid?.AllBasicsRestricted.GetBlockViaLocalPosition(new Vector3i(p[0],p[1],p[2]))?.item :
                    Resolve(op.Block ?? "");
                if (item == null) throw new ArgumentException("Cannot identify the block to rotate.");
                cost = item.GetInventoryMaterialCostWithResources();
                if (op.Action != "rotate")
                {
                    diameter=VehicleProfiles.PropellerDiameter(item.Code?.ClassName);
                    if (item.ComponentId.Guid == VesselPlans.Twin) guns++;
                    else if (diameter==0) other++;
                }
            }
            else if (op.Action is not ("remove" or "configure")) throw new ArgumentException("Unknown operation in resource estimate.");
            demand.Edit(op,diameter,r.Brief?.MinimumPowerReservePercent??0);
            if (double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0) throw new ArgumentException("Block cost unavailable.");
            total += cost;
            double? balance = null;
            if (!free && cost > 0 && grid != null)
            {
                var key = (grid,p[0],p[1],p[2]);
                if (!balances.TryGetValue(key,out balance))
                    balances[key] = balance = Authority.MaterialsAt(ship,grid.SafeLocalToGlobal(new Vector3i(p[0],p[1],p[2])));
                if (balance != null) available = Math.Min(balance.Value,available ?? balance.Value);
            }
            costs.Add(new { op.Key, Grid = op.Grid ?? "main", Materials = cost, AvailableHere = balance, PendingGrid = futureGrid });
        }
        double? shortfall = free || total == 0 ? 0d : available.HasValue && balances.Values.All(b => b != null)
            ? Math.Max(0,total-available.Value) : null;
        double addedPower = demand.Planned-demand.Existing;
        double twinDemand = guns*40/(16*.225+9);
        return new
        {
            GrossMaterials = total, EstimatedChargeBeforeRefunds = free ? 0 : total,
            MinimumKnownBalance = available, ConservativeShortfall = shortfall,
            EstimatedAdditionalFullDrivePower = addedPower,
            FullDrive=demand.Report(),
            CurrentFreePower = ship.PowerUsageCreationAndFuelRestricted.Power,
            PowerGapAtCurrentLoad = Math.Max(0,addedPower-ship.PowerUsageCreationAndFuelRestricted.Power),
            TwinMagazineAmmo = guns * 40, EstimatedTwinAmmoPerSecond = Round(twinDemand),
            TwinInitialAmmoGap = Math.Max(0,guns*40-ship.StorageRestricted.Ammo.CheckQuantity()),
            OtherAdditions = other, Costs = costs,
            Assumptions = "Gross placements include contents. Refunds excluded. Local stores can overlap. Child grid balances may be pending. Demand covers 1–3 m propellers in operation order and twin AA ammunition. Check FullDrive assumptions."
        };
    }

    private static EditOp[]? Recipe(MainConstruct ship, AllConstruct grid, Request r, string plan,
        VesselWindow trial, out string guidance)
    {
        guidance = "Choose a plan for a proposed assembly. Validate dimensions, cost and clearance before changing this ship.";
        if (plan is "" or "baseline" or "compare" or "reset") return null;
        if (!grid.IsMain && plan != "twin_aa")
            throw new ArgumentException("Plan this system on the main grid.");
        if (plan is "twin_aa" or "turret")
        {
            bool assembled = plan == "turret";
            var item = Resolve((assembled ? VesselPlans.Turret : VesselPlans.Twin).ToString());
            var ops = Guns(Candidates(grid,item,r,assembled),GridId(grid),assembled);
            guidance = ops == null ? "No clear mount found. Inspect candidate sites with find_mounts." :
                assembled ? "One-axis base with a 30 mm fixed cannon. The native command may move build focus. Only after permission, set allowFocusChange=true on the turret step. Inspect the child grid after placement." :
                "Each Twin 40mm Mk-H traverses by itself. Check line of fire, manual control, reload after 16 shots and AI links separately.";
            return ops;
        }
        if (plan == "stability") return Ballast(ship,trial,out guidance);
        var steps = new List<EditOp>();
        if (plan == "ai")
        {
            var store = ship.iBlockTypeStorage;
            if (store.MainframeStore.Count == 0)
            {
                if (r.Cell == null)
                {
                    guidance = "Choose a supported mainframe cell with space above for the radar, aft for processing and forward for the transmitter.";
                    return null;
                }
                steps.AddRange(VesselPlans.RadarMast(r.Cell));
            }
            var controllers = store.LocalWeaponControllerStore.CopyToList();
            var existing = grid.WeaponryRestricted.Weapons.Where(g => g != null && g.IsAlive && !(g is Turrets))
                .Select(g => (gun:g,cell:g.LocalPosition))
                .Concat(grid.AllBasicsRestricted.SubConstructList.Where(c => c.ActiveBlock is Turrets && c.ActiveBlock.IsAlive)
                    .Select(c => (gun:(ConstructableWeapon)c.ActiveBlock!,cell:c.SpawnedLocalPosition)));
            foreach (var (gun,p) in existing.Take(12))
            {
                if (controllers.Any(c => c.Weapons?.Contains(gun) == true)) continue;
                if (Free(grid,p.x,p.y-2,p.z) && grid.AllBasicsRestricted.GetAliveBlockViaLocalPosition(p.x,p.y-1,p.z) != null)
                    steps.Add(VesselPlans.Place("controller-" + steps.Count,VesselPlans.LocalController,
                        new[] { p.x,p.y-2,p.z },after: steps.Any(s => s.Key == "radio") ? "radio" : null));
            }
            guidance = "Check radar visibility and GPP. All-in-one weapon controllers sit two cells below existing main-grid guns where clear. Match radio channels to a transmitter, verify target detection and test the failsafe.";
        }
        else if (plan is "ammunition" or "power" or "propulsion")
        {
            if (r.Cell == null)
            {
                guidance = plan switch
                {
                    "power" => "Supply the generator cell. Reserve one cell aft and two forward, with a second layer over the two forward cells.",
                    "propulsion" => "Supply a submerged stern cell with support directly ahead and eight clear cells behind.",
                    _ => "Supply a protected ammo barrel cell away from machinery and access routes. Check reload under load before adding explosive storage."
                };
                return null;
            }
            var p = VesselPlans.Cell(r.Cell);
            if (plan == "power")
            {
                steps.AddRange(VesselPlans.Engine(p));
                guidance = "A generator, tank, cylinder, injector and two radiators. Verify fuel access, connected power and cooling under load.";
            }
            else if (plan == "ammunition")
            {
                steps.Add(VesselPlans.Place("ammo",VesselPlans.Ammo,p));
                guidance = "An ammo barrel improves material access for weapons and is explosive. Existing access may already sustain the guns.";
            }
            else
            {
                if (grid.AllBasicsRestricted.GetAliveBlockViaLocalPosition(p[0],p[1],p[2]+1) == null ||
                    Enumerable.Range(1,8).Any(i => !Free(grid,p[0],p[1],p[2]-i)))
                {
                    guidance = "The forward attachment is missing or the eight-metre propeller wash is blocked.";
                    return null;
                }
                var screw=VesselPlans.Place("screw",Propulsion.Propeller,p);
                var budget=new DriveBudget(ship);
                double headroom=budget.Balance-budget.Capacity*(r.Brief?.MinimumPowerReservePercent??20)/100;
                var scale=VehicleProfiles.ScaleForBudget(headroom,PropulsionConstants.MaxPowerScale,
                    k=>PropellerDraw(PropulsionConstants.BasePropellerForce,k));
                if (scale<=0) throw new ArgumentException("Insufficient reserve to run a new propeller. Review list_resources.");
                screw.Settings=ForwardSettings(scale,0,1);
                steps.Add(screw);
                guidance = "Verify submersion and rudder clearance. Use fit_propulsion for a matched pair with a power reserve, or list_resources for full drive demand.";
            }
        }
        else throw new ArgumentException("Unknown system plan.");
        foreach (var step in steps)
        {
            var p = step.Cell;
            if (!Free(grid,p[0],p[1],p[2]))
            {
                guidance = $"The {step.Key} position is occupied. Choose another anchor.";
                return null;
            }
        }
        return steps.Count > 0 ? steps.ToArray() : null;
    }

    private static EditOp[]? Ballast(MainConstruct ship, VesselWindow w, out string guidance)
    {
        guidance = VesselTrial.Advice(w);
        if (!w.Complete || !w.Stationary || w.ExcessiveHeel || w.PumpPending || w.MaxUnderwaterLeaks > 0 ||
            w.MaxFlooded > .05 || !(w.Rolling || w.SteadyList || w.SteadyTrim)) return null;
        var data = ship.AllBasicsRestricted;
        if (data.IsDamaged() || ship.iBlockTypeStorage.OnlyAirPumpStore.Count == 0 ||
            ship.iBlockTypeStorage.OnlyAirPumpStore.CopyToList().Any(p => !p.IsTurnedOn()))
        {
            guidance += " Verify intact compartments and reserve buoyancy before adding ballast.";
            return null;
        }
        var low = data.GetMin();
        var high = data.GetMax();
        var center = ship.PartPhysicsRestricted.TotalMassInterface.LCOM;
        int mid = (high.x + low.x)/2;
        int highEnd = ship.SafeLocalToGlobal(new Vector3i(0,0,1)).y > ship.SafeLocalToGlobal(new Vector3i(0,0,-1)).y ? 1 : -1;
        int highSide = ship.SafeLocalToGlobal(new Vector3i(1,0,0)).y > ship.SafeLocalToGlobal(new Vector3i(-1,0,0)).y ? 1 : -1;
        for (int y = low.y + 1; y < Math.Min(low.y + 5,center.y); y++)
        for (int shift = 0; shift <= 12; shift++)
        for (int distance = 2; distance <= Math.Min(6,high.x-mid-1); distance++)
        {
            int z = (int)Math.Round(center.z) + (w.SteadyTrim ? highEnd*(shift+3) : shift%2 == 0 ? shift/2 : -(shift+1)/2);
            bool Candidate(int x)
            {
                var floor = data.GetAliveBlockViaLocalPosition(x,y-1,z);
                if (floor == null || !floor.item.ExtraSettings.StructuralComponent || !Free(ship,x,y,z) ||
                    !Free(ship,x,y+1,z)) return false;
                for (int top = y+2; top <= Math.Min(high.y,y+20); top++)
                {
                    var ceiling = data.GetAliveBlockViaLocalPosition(x,top,z);
                    if (ceiling != null) return ceiling.item.ExtraSettings.StructuralComponent;
                }
                return false;
            }
            if (w.SteadyList)
            {
                int x = mid + highSide*distance;
                if (!Candidate(x)) continue;
                guidance += " If the existing load cannot move, test this single low block on the higher side of a copy. Check reserve buoyancy and compare roll, trim and draft.";
                return new[] { VesselPlans.Place("balance",VesselPlans.Lead,new[] { x,y,z }) };
            }
            if (!Candidate(mid-distance) || !Candidate(mid+distance)) continue;
            guidance += " This optional pair is inside existing bounds. Inspect adjacent spaces and reserve buoyancy on a copy. Compare draft and roll under the same conditions.";
            return new[]
            {
                VesselPlans.Place("port-ballast",VesselPlans.Lead,new[] { mid-distance,y,z }),
                VesselPlans.Place("starboard-ballast",VesselPlans.Lead,new[] { mid+distance,y,z },after:"port-ballast")
            };
        }
        guidance += " No suitable low ballast location was identified.";
        return null;
    }
}
