using System.Globalization;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private readonly Queue<(string id,string ship,Dictionary<string,string> fields)> readings=new();
    private void ResetEngineering()
    {
        readings.Clear();
        designs.Clear();
        repairHistory.Clear();
    }

    internal static string[] ReviewEngineering(MainConstruct ship,EditOp[] ops,DesignBrief? brief)
    {
        var notes=brief?.Review(ops).ToList()??new List<string>();
        DriveBudget? budget=brief?.MinimumPowerReservePercent!=null ? new DriveBudget(ship) : null;
        int bots=brief?.RepairBots==null ? 0 :
            ship.iBlockTypeStorage.EntireBlockCatalogue.GetBlockListingByItemGuid(RepairBotId)?.Count??0;
        foreach (var op in ops)
        {
            if (op?.Cell?.Length!=3) continue;
            int diameter=0;
            if (op.Action is "place" or "replace")
            {
                var item=Resolve(op.Block??"");
                diameter=VehicleProfiles.PropellerDiameter(item.Code?.ClassName);
                if (item.ComponentId.Guid==RepairBotId) bots++;
            }
            if (op.Action is "remove" or "replace" && op.Grid?.StartsWith("@")!=true)
            {
                var old=Grid(ship,op.Grid).AllBasicsRestricted.GetBlockViaLocalPosition(op.Cell[0],op.Cell[1],op.Cell[2]);
                if (old?.item.ComponentId.Guid==RepairBotId) bots--;
                if (old is Propeller) budget??=new DriveBudget(ship);
            }
            if (diameter>0 || op.Settings?.ContainsKey("powerScale")==true) budget??=new DriveBudget(ship);
            budget?.Edit(op,diameter,brief?.MinimumPowerReservePercent??0);
        }
        if (brief?.RepairBots is int minimum && bots<minimum) notes.Add($"Projected repair bot count {bots} below target {minimum}.");
        if (budget!=null)
        {
            var target=brief?.MinimumPowerReservePercent??0;
            if (budget.Unfunded>0) notes.Add($"{budget.Unfunded} automatic propeller(s) lack power after reserve. Use fit_propulsion for joint budgeting.");
            if (budget.Balance<budget.Capacity*target/100)
                notes.Add($"Projected full-drive reserve {budget.Balance:0.#} power against {target:0.#}% target. Use list_resources and fit_propulsion before applying.");
        }
        return notes.ToArray();
    }

    private Reply Monitor(MainConstruct ship,Request r)
    {
        var inventory=ship.iBlockTypeStorage;
        var hull=ship.AllBasicsRestricted;
        var power=ship.PowerUsageCreationAndFuel;
        var pumps=inventory.OnlyAirPumpStore.CopyToList();
        var fields=new Dictionary<string,string>();
        void Add(string name,object value) => fields[name]=Convert.ToString(value,CultureInfo.InvariantCulture)??"";
        Add("alive",hull.GetNumberAliveBlocks());
        Add("destroyed",hull.GetNumberDeadBlocks());
        Add("geometrySample",Signature(ship));
        Add("engineCount",inventory.FuelEngineStore.Count+inventory.ElectricEngineStore.Count);
        Add("freePower",Math.Round(power.Power));
        Add("demandGap",Math.Round(Math.Max(0,power.Users.Sum(u=>(double)u.IdealPower)-power.MaxPower)));
        Add("rollDeg",Math.Round(ship.Roll,1)); Add("pitchDeg",Math.Round(ship.Pitch,1));
        Add("speedMps",Math.Round(ship.Velocity.magnitude,1));
        Add("propulsion",inventory.PropulsionStore.Count);
        Add("sensorsLinked",inventory.DetectionComponents.CopyToList().Count(s=>s.LinkedUp));
        Add("controllersLinked",inventory.LocalWeaponControllerStore.CopyToList().Count(s=>s.LinkedUp));
        Add("mainframes",inventory.MainframeStore.Count);
        Add("leaks",pumps.Sum(p=>p.UnderwaterLeaks));
        Add("maxFloodingPercent",pumps.Count==0?0:Math.Round(100*pumps.Max(p=>p.FloodedFraction)));
        Add("ammo",Math.Floor(ship.StorageRestricted.Ammo.CheckQuantity()));
        Add("fuel",Math.Floor(ship.StorageRestricted.Fuel.CheckQuantity()));
        Add("materials",Math.Floor(ship.GetForce()?.Material?.Quantity??0));
        var prior=readings.FirstOrDefault(s=>s.id==r.Revision && s.ship==r.ShipId);
        string[] changed=EngineeringPolicy.Changes(prior.fields,fields);
        string token=prior.id;
        if (changed.Length>0 || token==null)
        {
            token=Guid.NewGuid().ToString("N");
            readings.Enqueue((token,r.ShipId!,fields));
            while (readings.Count>64) readings.Dequeue();
        }
        return Data("Main hull counts and sampled geometry. Reuse Revision for deltas. Use inspect_damage for partial health.",
            new { Revision=token,Delta=prior.fields!=null,Changed=changed.Length,
                Values=fields.Where(p=>changed.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value) });
    }

    private Reply Engineering(MainConstruct ship,AllConstruct grid,Request r)
    {
        if (r.Action=="watch_ship") return Monitor(ship,r);
        if (r.Action!="commission_ship") return DamageReport(ship,grid,r);
        if (r.Plan is not (null or "read" or "baseline" or "compare" or "reset"))
            return Reply.Fail("Choose baseline, compare, read or reset.");
        var trial=Observe(ship,r.Plan??"read");
        var window=trial.Window();
        var notes=new List<string>(Gaps(ship));
        var store=ship.iBlockTypeStorage;
        var brief=r.Brief;
        var budget=new DriveBudget(ship);
        var profile=(r.Query??brief?.VehicleProfile)?.Trim().ToLowerInvariant();
        var blocks=SurveyBlocks(ship).ToList();
        int bots=blocks.Count(b=>b.IsAlive && b.item.ComponentId.Guid==RepairBotId);
        int broken=blocks.Count(b=>!b.IsAlive);
        int damaged=blocks.Count(b=>b.IsAlive && b.CurrentHealth+.001f<b.MaximumHealth);
        var helms=blocks.OfType<VehicleController>().Where(c=>c.IsAlive).Select(h=>
            new {Block=Locator(h),Mode=h.Data?.Type?.Us.ToString()}).ToArray();
        var ai=store.MainframeStore.CopyToList().Select(m=>
        {
            var pack=m.Pack;
            string? routine=pack!=null && pack.GetSelectedManoeuvre(out var active) ? active?.GetType().Name : null;
            if (routine==null) notes.Add("No active manoeuvre. Use configure_vehicle for navigation.");
            if (pack?.Movement?.Us.ToString()=="Off") notes.Add("AI movement is disabled.");
            if (pack!=null && pack.GetSelectedManoeuvre(out var selected) &&
                selected is BrilliantSkies.Ai.Modules.Manoeuvre.Examples.Ftd.ShipManoeuvre nav &&
                nav.CircleSeen>pack.Adjustments.TurningCircle.Us) notes.Add("Observed turn exceeds the configured turning circle.");
            return new {Block=Locator(m),Routine=routine,Movement=pack?.Movement?.Us.ToString()};
        }).ToArray();
        if (helms.Length==0) notes.Add("No live manual vehicle controller.");
        if (profile!=null)
        {
            var spec=VehicleProfiles.Get(profile);
            if (helms.Any(h=>h.Mode!=spec.Helm)) notes.Add("Manual helm mode differs from the vehicle profile.");
            if (ai.Any(a=>!VehicleProfiles.MatchesRoutine(spec.Manoeuvre,a.Routine??""))) notes.Add("AI manoeuvre differs from the vehicle profile.");
            if (spec.Manoeuvre=="ship" && !blocks.Any(b=>b is Rudder && b.IsAlive))
                notes.Add("No rudder found. Verify differential or vectored steering.");
        }
        if (broken>0 || damaged>0) notes.Add("Damage may affect this trial. Use assess_repair.");
        if (brief?.RepairBots>bots) notes.Add("Too few live repair bots.");
        if (brief?.PrimaryWeaponSlot is int slot && !ship.MainWeaponsRestricted.GetAllWeapons().Any(w=>
            w!=null && w.IsAlive && w is not Turrets && (w.WeaponSlotMask&(1<<slot))!=0))
            notes.Add($"No live weapon on slot {slot}.");
        if (brief?.ClearCells.Any(c=>ship.AllBasicsRestricted.GetBlockViaLocalPosition(c[0],c[1],c[2])!=null)==true)
            notes.Add("An explicit passage cell is occupied.");
        if (brief?.ProtectedMainframe==true)
        {
            foreach (var m in store.MainframeStore.CopyToList())
                if (!Enclosed(m)) notes.Add("Mainframe has an unarmored direction within three cells.");
        }
        if (brief?.RoundedHull==true || brief?.Walkable==true || brief?.PreserveSymmetry==true)
            notes.Add("Review hull shape and passage continuity with inspect_geometry. These goals still require visual review.");
        if (budget.Balance<budget.Capacity*(brief?.MinimumPowerReservePercent??0)/100)
            notes.Add("Insufficient predicted power reserve at simultaneous full propulsion.");
        if (budget.CurrentDemand>budget.Capacity) notes.Add("Current demand exceeds engine output.");
        if ((profile==null || profile=="surface_ship") && (window.SteadyList || window.SteadyTrim || window.Rolling || window.ExcessiveHeel))
            notes.Add("Attitude outside trial tolerances. Inspect stability before increasing drive.");
        if ((profile==null || profile is "surface_ship" or "hydrofoil" or "submarine") &&
            (window.MaxUnderwaterLeaks>0 || window.MaxFlooded>.01)) notes.Add("Check flooding and underwater leaks.");
        var handling=Handling(ship,blocks,profile,window,notes);
        var com=ship.PartPhysicsRestricted.TotalMassInterface.LCOM;
        double freeboard=ship.AltitudeOfComAboveMeanSeaLevel-com.y+(brief?.DeckY??0)+.5;
        if ((profile==null || profile is "surface_ship" or "hydrofoil") && brief?.TargetFreeboard is double target && Math.Abs(freeboard-target)>.5)
            notes.Add("Estimated upright deck height differs from target by over 0.5 m.");
        return Data("Passive trial only. Sample at rest and under player-controlled drive. Waypoint response, firing and human access require observation.",
            new { Status=!window.Complete?"sampling":notes.Count!=0?"review":"observed_checks_passed",
                Warnings=notes.Distinct().ToArray(),Profile=profile,Brief=brief,Helms=helms,Navigation=ai,
                Destroyed=broken,Damaged=damaged,RepairBots=bots,FreeboardEstimateMetres=Round(freeboard),DeckY=brief?.DeckY??0,
                Handling=handling,FullDrive=budget.Report(),Trial=Motion(ship,trial,window,profile),Connections=Ai(ship,0) });
    }

    private static bool Enclosed(Block brain)
    {
        var data=((AllConstruct)brain.GetConstructableOrSubConstructable()).AllBasicsRestricted;
        var p=brain.LocalPosition;
        foreach (var axis in new[]{(1,0,0),(-1,0,0),(0,1,0),(0,-1,0),(0,0,1),(0,0,-1)})
        {
            bool guarded=false;
            for (int n=1;n<=3;n++)
            {
                var b=data.GetBlockViaLocalPosition(p.x+n*axis.Item1,p.y+n*axis.Item2,p.z+n*axis.Item3);
                if (b!=null && b.IsAlive && b.item.ExtraSettings.StructuralComponent && b.item.ArmourClass>=30)
                { guarded=true; break; }
            }
            if (!guarded) return false;
        }
        return true;
    }
}
