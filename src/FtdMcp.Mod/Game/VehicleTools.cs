using System.Globalization;
using BrilliantSkies.Core.Widgets;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private static Reply VehicleTools(MainConstruct ship,AllConstruct grid,Request request)
    {
        if (!grid.IsMain) return Reply.Fail("Choose the main grid.");
        return request.Action=="fit_propulsion" ? FitPair(ship,request) : ControlProfile(ship,request);
    }

    private static object? OptionalForecast(MainConstruct ship,EditOp[]? steps,List<string> warnings)
    {
        if (steps==null || steps.Length==0) return null;
        if (steps.Length<=ForecastLimit) return Forecast(ship,new Request { Operations=steps });
        warnings.Add($"Forecast omitted. The {steps.Length} suggested operations exceed the limit of {ForecastLimit}.");
        return null;
    }

    private static Reply ControlProfile(MainConstruct ship,Request r)
    {
        var profile=VehicleProfiles.Get(r.Plan);
        var helms=ship.iBlockTypeStorage.ControllerStore.CopyToList().OfType<VehicleController>()
            .Where(b=>b.IsAlive && b.GetConstructableOrSubConstructable()==ship).ToList();
        var brains=ship.iBlockTypeStorage.MainframeStore.CopyToList()
            .Where(b=>b.IsAlive && b.GetConstructableOrSubConstructable()==ship).ToList();
        var warnings=new List<string>(Gaps(ship));
        var ops=new List<EditOp>();
        T? Choose<T>(List<T> candidates,int[]? cell,string key) where T:Block
        {
            if (cell!=null)
            {
                var found=Target(ship,cell);
                if (found is T chosen && candidates.Contains(chosen)) return chosen;
                throw new ArgumentException($"Choose an installed {typeof(T).Name} for {key}.");
            }
            if (candidates.Count==1) return candidates[0];
            warnings.Add(candidates.Count==0 ? $"Missing {typeof(T).Name} on the main grid." :
                $"Multiple {typeof(T).Name} blocks. Choose {key} to include it.");
            return null;
        }
        var helm=Choose(helms,r.Min,"controllerCell");
        var brain=Choose(brains,r.Cell,"mainframeCell");
        string manual=r.Query??profile.Helm;
        if (!string.Equals(manual,"waterSimple",StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(manual,"air",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose waterSimple or air for the manual controller.");
        if (helm!=null && !string.Equals(helm.Data?.Type?.Us.ToString(),manual,StringComparison.OrdinalIgnoreCase))
            ops.Add(Suggest(helm,new() { ["controllerMode"]=manual }));
        var ai=new Dictionary<string,string> { ["manoeuvre"]=profile.Manoeuvre,["altReferenceType"]=profile.Altitude };
        var pack=brain?.Pack;
        bool changing=pack==null || !pack.GetSelectedManoeuvre(out var selected) ||
            !VehicleProfiles.MatchesRoutine(profile.Manoeuvre,selected.GetType().Name);
        if (changing)
        {
            foreach (var item in VehicleProfiles.Envelope(profile.Manoeuvre)) ai[item.Key]=item.Value;
            if (profile.Manoeuvre=="ship") ai["allowHover"]="false";
            if (profile.Manoeuvre=="six_axis") warnings.Add("Review initial submarine operating band of 5 to 50 metres below water before enabling movement.");
        }
        // Hydrofoils and ordinary ships share a manoeuvre. A pre-existing ship routine
        // still needs hover enabled when converting to a hydrofoil.
        if (profile.Manoeuvre=="ship") ai["allowHover"]=string.Equals(r.Plan?.Trim(),"hydrofoil",StringComparison.OrdinalIgnoreCase)?"true":"false";
        if (r.Config!=null)
            foreach (var item in r.Config)
            {
                if (item.Key=="manoeuvre" && !string.Equals(item.Value,profile.Manoeuvre,StringComparison.OrdinalIgnoreCase))
                    return Reply.Fail("Use inspect_ai for a different manoeuvre or choose a matching profile.");
                ai[item.Key]=item.Value;
            }
        if (brain!=null && pack!=null)
        {
            if (pack.Movement.Us.ToString()=="Off" && !ai.ContainsKey("movement"))
                warnings.Add("AI movement is disabled. Specify movement Fleet or Automatic to enable it.");
            var existing=NativeEditor.CombatSettings(brain,null);
            var delta=ai.Where(x=>!existing.TryGetValue(x.Key,out var old) ||
                !string.Equals(old,x.Value,StringComparison.OrdinalIgnoreCase)).ToDictionary(x=>x.Key,x=>x.Value);
            if (pack.GetSelectedManoeuvre(out var current) && VehicleProfiles.MatchesRoutine(ai["manoeuvre"],current.GetType().Name))
                delta.Remove("manoeuvre");
            if (pack.GetSelectedBehaviour(out var behaviour) && ai.TryGetValue("behaviour",out var wanted) &&
                VehicleProfiles.MatchesRoutine(wanted,behaviour.GetType().Name)) delta.Remove("behaviour");
            if (delta.Count>0) ops.Add(Suggest(brain,delta,ops.Count));
        }
        else if (brain!=null) warnings.Add("Wait for the mainframe to initialise.");
        var pids=ship.AllBasicsRestricted.AliveAndDead.Blocks.OfType<PIDGP>()
            .Where(p=>p.IsAlive && p.Data!=null && p.Controller!=null).ToList();
        var heights=pids.Where(p=>(p.Data.InputType.Us.ToString() is "AltitudeAboveSeaLevel" or "AltitudeAboveWaves") &&
            (p.Data.OutputType.Us.ToString() is "PropulsionVertical" or "AirpumpFraction" or "HydrofoilAngle")).ToArray();
        double? setPoint=null;
        if (r.Budget is double freeboard)
        {
            if (profile.Manoeuvre is not ("ship" or "six_axis" or "hover"))
                return Reply.Fail("Choose a waterborne profile for targetFreeboard.");
            double height=VehicleProfiles.HeightSetPoint(freeboard,r.Length,ship.PartPhysicsRestricted.TotalMassInterface.LCOM.y);
            setPoint=height;
            if (heights.Length==0) warnings.Add("No compatible height PID. Add a PID with a sea or wave input and a vertical drive, pump or foil output.");
            foreach (var pid in heights)
            {
                var c=pid.Controller;
                if (c.FakeSetPointInUse.Us && Math.Abs(c.FakeSetPoint.Us-height)<.0005) continue;
                if (c.FakeSetPointInUse.Locked || c.FakeSetPoint.Locked)
                {
                    warnings.Add("A height PID is locked and was skipped.");
                    continue;
                }
                ops.Add(Suggest(pid,new() { ["pidOverride"]="true", ["pidSetPoint"]=height.ToString(CultureInfo.InvariantCulture) },ops.Count));
            }
            warnings.Add("Height assumes an upright hull and the selected deck layer. Wave and sea level inputs retain their original reference. Verify gains and actuator direction.");
        }
        var budget=new DriveBudget(ship);
        if (r.Tuning!=null)
        {
            r.Tuning.Validate();
            var bank=DriveBank(ship,r,Array.Empty<Propeller>(),warnings);
            double available=budget.Balance+bank.Sum(d=>d.Draw(d.Power))-budget.Capacity*Reserve(r)/100;
            double factor=DriveMix.BudgetFactor(available,0,1,k=>bank.Sum(d=>d.Draw(d.Power*k)));
            if (factor<=0 && bank.Count>0) warnings.Add("Insufficient capacity for forward drives. No power reduction to zero proposed.");
            else PlanBank(bank,r.Tuning,ops,warnings,factor);
            PlanControls(ship,r,ops,warnings);
        }
        if (budget.Balance<0) warnings.Add("Simultaneous full propulsion exceeds sampled capacity.");
        var suggested=ops.ToArray();
        var forecast=r.Tuning==null?null:OptionalForecast(ship,suggested,warnings);
        return Data("Review Suggested with preview_edit. Existing movement and combat behaviour are retained unless explicitly supplied. Verify manual authority, waypoints and stability with a live trial.",
            new { VehicleProfile=r.Plan, ManualController=manual, AiSettings=ai, profile.Guidance,
                TargetFreeboard=r.Budget,DeckY=r.Length,HeightSetPoint=setPoint,
                Pids=pids.Select(p=>new { Block=Locator(p),Input=p.Data.InputType.Us.ToString(),Output=p.Data.OutputType.Us.ToString(),
                    Override=p.Controller.FakeSetPointInUse.Us,SetPoint=p.Controller.FakeSetPoint.Us }).ToArray(),
                Controllers=helms.Take(PageSize).Select(h=>new { Block=Locator(h),Settings=NativeEditor.VehicleSettings(h,null) }).ToArray(),
                Mainframes=brains.Take(PageSize).Select(m=>new { Block=Locator(m),Settings=NativeEditor.CombatSettings(m,null) }).ToArray(),
                FullDrive=budget.Report(), Forecast=forecast,
                Warnings=warnings },null,suggested);
    }

    private static Reply FitPair(MainConstruct ship,Request r)
    {
        var pair=VehicleProfiles.Pair(VesselPlans.Cell(r.Cell),r.Width,r.Beam);
        if (r.Member<0 || r.Member>100) throw new ArgumentException("Use reservePercent 0 to 100.");
        bool circular=r.Plan=="circular";
        string name=(r.Width==3 ? "Huge propeller" : "Boat Propeller")+(circular ? " circular":"")+(r.Width==2 ? " 2m":"");
        var item=Resolve(name);
        if (VehicleProfiles.PropellerDiameter(item.Code?.ClassName)!=r.Width)
            return Reply.Fail("Installed item does not match the requested propeller diameter.");
        var budget=new DriveBudget(ship);
        var mounted=new Dictionary<int,Propeller>();
        foreach (var p in pair)
        {
            var b=ship.AllBasicsRestricted.GetAliveBlockViaLocalPosition(p[0],p[1],p[2]);
            if (b is Propeller prop && prop.item.ComponentId.Guid==item.ComponentId.Guid &&
                Quats.QuaternionToIndex(prop.LocalRotation)==0 && Point(prop.LocalPosition).SequenceEqual(p))
                mounted.Add(p[0],prop);
        }
        double replacedPeak=mounted.Values.Sum(b=>PropellerDraw(b.MaxThrust,b.Propulsion.PowerScale.Us));
        var warnings=new List<string>();
        var tuning=r.Tuning??=new VehicleTune { ReservePercent=r.Member };
        tuning.Validate();
        var bank=DriveBank(ship,r,mounted.Values,warnings);
        double released=bank.Sum(d=>d.Draw(d.Power));
        double capacity=budget.Balance+replacedPeak+released-Reserve(r)*budget.Capacity/100;
        double thrust=PropulsionConstants.BasePropellerForce*r.Width*r.Width;
        double max=PropulsionConstants.MaxPowerScale;
        double draw(double scale)=>PropellerDraw(thrust,scale)*2;
        double factor=DriveMix.BudgetFactor(capacity,0,1,k=>draw(r.Budget??max*k)+bank.Sum(d=>d.Draw(d.Power*k)));
        double scale=r.Budget??max*factor;
        if (r.Budget.HasValue && (double.IsNaN(scale) || scale<=0 || scale>max))
            throw new ArgumentException($"Choose powerScale above zero and up to {max}.");
        var issues=new List<string>();
        if (factor<=0 || scale<=0 || draw(scale)+bank.Sum(d=>d.Draw(d.Power*factor))>capacity+0.001) issues.Add("Insufficient reserve for this pair. Increase available engine capacity or lower the requested scale or reserve.");
        var ops=new List<EditOp>();
        double lever(int[] p)=>ship.PartPhysicsRestricted.TotalMassInterface.LCOM.x-p[0]-(r.Width==2?.5:0);
        var pairLevers=pair.Select(lever).ToArray();
        var levers=pairLevers.Concat(bank.Select(d=>d.Lever)).ToArray();
        double outer=levers.Max(v=>Math.Abs(v));
        if (pairLevers[0]*pairLevers[1]>=0) warnings.Add("The centers do not straddle the center of mass. Check asymmetric thrust.");
        PlanBank(bank,tuning,ops,warnings,factor,levers);
        foreach (var p in pair)
        {
            string side=p[0]<r.Beam ? "port" : "starboard";
            mounted.TryGetValue(p[0],out var existing);
            if (ship.AllBasicsRestricted.GetAliveBlockViaLocalPosition(p[0],p[1],p[2]+1)==null)
                issues.Add($"Missing forward support at the {side} hub.");
            var start=r.Width==3 ? -1 : 0;
            bool blocked=false, occupied=false;
            for(int dx=start;dx<start+r.Width;dx++)
            for(int dy=start;dy<start+r.Width;dy++)
            {
                int x=p[0]+dx,y=p[1]+dy,z=p[2];
                occupied|=existing==null ? !Free(ship,x,y,z) :
                    !ReferenceEquals(existing,ship.AllBasicsRestricted.GetBlockViaLocalPosition(x,y,z));
                for(int d=1;d<=8;d++) blocked|=!Free(ship,x,y,z-d);
            }
            if (occupied) issues.Add($"The {side} footprint is occupied.");
            if (blocked) issues.Add($"The {side} wash is obstructed within 8 m.");
            var hub=ship.SafeLocalToGlobal(new BrilliantSkies.Core.Types.Vector3i(p[0],p[1],p[2]));
            if (hub.y>=0) warnings.Add($"The {side} hub is currently above mean sea level.");
            if (Locked(r,"main",p)) issues.Add("A selected drive is locked or excluded.");
            double yaw=DriveMix.Yaw(lever(p),outer,tuning.YawAssist,Stack(levers,lever(p)));
            var desired=ForwardSettings(scale,yaw,1);
            if (existing!=null)
            {
                var current=existing.Propulsion.PowerScale;
                if (current.Us<0) issues.Add($"The {side} propeller has reversed power scaling. Review it manually.");
                else if (scale>0) AddDriveChange(existing,desired,ops,issues);
                continue;
            }
            var place=VesselPlans.Place(side,item.ComponentId.Guid,p);
            place.Settings=desired;
            ops.Add(place);
        }
        var suggested=issues.Count==0 ? ops.ToArray() : null;
        var forecast=OptionalForecast(ship,suggested,warnings);
        return Data("Use one preview with editApproved on apply. Drive power and steering are written in the placement callback. Check the receipt and test straight drive and both turns under load.",
            new { Block=name, Anchors=pair, RequestedReservePercent=Reserve(r), Scale=scale, PairPeak=Round(draw(scale)),
                ExistingMatchingCount=mounted.Count, PeakBeforeLimits=Round(replacedPeak+(2-mounted.Count)*draw(max)/2),
                Current=budget.Report(), ProjectedReserve=Round(budget.Balance+replacedPeak+released-draw(scale)-bank.Sum(d=>d.Draw(d.Power*factor))),
                Issues=issues,Warnings=warnings, Forecast=forecast },
            null,suggested);
    }
}
