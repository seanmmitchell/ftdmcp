using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    internal static string StartupReport(MainConstruct ship)
    {
        try
        {
            var notes=new List<string>();
            var budget=new DriveBudget(ship);
            int count=0,manual=0,turning=0;
            foreach(var d in Engines(ship))
            {
                count++;
                if (d.Propulsion.AutomaticControlType.Us.ToString()=="Off") manual++;
                if (Math.Abs(d.Propulsion.YawScale.Us)>.001) turning++;
            }
            if (budget.Balance<0) notes.Add($"Peak shortfall {-budget.Balance:0.#} power. Review list_resources.");
            if (count>1 && manual==count && turning==0) notes.Add("No manual differential steering. Check rudder or independent steering.");
            if (ship.iBlockTypeStorage.MainframeStore.Count==0) notes.Add("Check navigation AI.");
            if (ship.iBlockTypeStorage.ControllerStore.Count==0) notes.Add("Check manual helm.");
            return $"Preserved configuration. {count} powered drives. "+string.Join(" ",notes)+" Use commission_ship to inspect handling.";
        }
        catch(Exception) { return "Configuration preserved. Wait for initialization and use commission_ship."; }
    }

    private static object Handling(MainConstruct ship,List<Block> blocks,string? profile,VesselWindow window,List<string> notes)
    {
        var powered=Engines(ship).ToArray();
        var surfaces=blocks.Where(b=>b.IsAlive && NativeEditor.Surface(b)!=null).ToList();
        var wheels=powered.OfType<DriveWheel>().ToList();
        int vertical=powered.Count(d=>Math.Abs(d.LocalInHullPropulsionActualForwards.y)>.8);
        int lateral=powered.Count(d=>Math.Abs(d.LocalInHullPropulsionActualForwards.x)>.8);
        int ground=wheels.Count(w=>w.IsGrounded);
        int lift=surfaces.Count(s=>s is Hydrofoil);
        int control=surfaces.Count(s=>s is AirElevator or Aileron or AirRudder or ControlSurfacePivot);
        var trials=new List<string>{"Sustain each turn separately and compare signed yaw rates."};
        switch(profile)
        {
            case "surface_ship":
                trials.Add("Check straight and reverse travel, freeboard and roll.");
                if (window.Complete && Math.Abs(window.DriveMean)>.5 && Math.Abs(window.SignedSpeedMean)<.25)
                    notes.Add("Little forward motion under sustained drive. Check propeller orientation, immersion and wash.");
                break;
            case "hydrofoil":
                if (lift==0 && control==0) notes.Add("No active hydrofoil or custom control surface detected.");
                trials.Add("Record takeoff, cruise height and slowdown. Compare altitude span at similar speed.");
                break;
            case "submarine":
                if (window.AltitudeMean>=0 && window.Complete) notes.Add("Submerged depth control remains untested.");
                if (vertical==0 && lift==0) notes.Add("Verify ballast or an independent depth actuator.");
                trials.Add("Hold depth, dive and ascend with seabed clearance. Check each intended translation axis.");
                break;
            case "aircraft":
                if (control==0) notes.Add("No standard flight control surfaces found. Verify alternate attitude control.");
                if (window.Stationary) notes.Add("Flight trial requires forward speed or a vertical takeoff test.");
                trials.Add("Record climb, banked turns and recovery. Verify lift at minimum operating speed.");
                break;
            case "hovercraft":
                if (vertical==0) notes.Add("No powered lift drive found. Verify alternative lift and reserve.");
                trials.Add("Hold clearance while translating and turning. Check lift reserve under cargo load.");
                break;
            case "land":
                if (wheels.Count==0) notes.Add("No active drive wheels found. Verify tracks or an alternate drive.");
                else if (ground==0) notes.Add("No wheel currently in contact. Repeat on the ground.");
                trials.Add("Observe turns, braking, reverse, grade and wheel contact. Verify traction under load.");
                break;
            default: notes.Add("Supply a vehicleProfile for a specific handling assessment."); break;
        }
        if (window.Complete && window.PortInputSamples+window.StarboardInputSamples>=window.Samples*.75 &&
            Math.Abs(window.TurnRateMean)<.1) notes.Add("Little net turning during sampled steering input. Test one direction at a time.");
        int unknown=blocks.Count(b=>b.IsAlive && b is CommonPropulsionBlock &&
            (b is not BlockWithPropulsion motor || Efficiency(motor)<=0));
        if (unknown>0) notes.Add("Some drive types lack a peak demand model. Verify the reserve under load.");
        return new {Powered=powered.Length,Vertical=vertical,Lateral=lateral,Wheels=wheels.Count,Grounded=ground,
            TurnWheels=wheels.OfType<TurnWheel>().Count(),Hydrofoils=lift,FlightSurfaces=control,UnknownDrivePeak=unknown,
            SignedSpeedMps=window.SignedSpeedMean,AltitudeMetres=window.AltitudeMean,AltitudeRangeMetres=window.AltitudeSpan,
            TurnDegreesPerSecond=window.TurnRateMean,window.PortInputSamples,window.StarboardInputSamples,
            NextTrials=trials,Verification="Observed samples only. Compare the requested manoeuvres to actual response before declaring handling validated." };
    }
}
