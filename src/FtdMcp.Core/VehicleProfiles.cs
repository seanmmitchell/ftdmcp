namespace FtdMcp.Core;

// Profiles target a live copy only. Never mutate a preset or invent a helm mode.
public static class VehicleProfiles
{
    public static (string Helm,string Manoeuvre,string Altitude,string Guidance) Get(string? profile) =>
        profile?.Trim().ToLowerInvariant() switch
        {
            "surface_ship"=>("waterSimple","ship","OnWater","Check forward drive, steering, roll, pitch and freeboard under load."),
            "hydrofoil"=>("waterSimple","ship","OnWater","Confirm foil incidence, ride height and control authority at takeoff and cruise."),
            "submarine"=>("air","six_axis","Above","Use full-axis manual input. Confirm depth limits and verify submerged control authority before moving."),
            "aircraft"=>("air","airplane","Above","Confirm lift, control surfaces, minimum speed and safe altitude."),
            "hovercraft"=>("air","hover","Above","Check vertical thrust, heading and altitude reserve before hovering."),
            "land"=>("waterSimple","land","OnLand","Check ground clearance, traction, steering and reverse drive."),
            _=>throw new ArgumentException("Choose surface_ship, hydrofoil, submarine, aircraft, hovercraft or land.")
        };

    public static bool MatchesRoutine(string? alias,string name) => alias?.Trim().ToLowerInvariant() switch
    {
        "ship"=>name=="ShipManoeuvre",
        "land"=>name=="LandManoeuvre",
        "airplane"=>name=="ManoeuvreAirplane",
        "hover"=>name=="ManoeuvreHover",
        "six_axis"=>name=="ManoeuvreSixAxis",
        "circle"=>name=="BehaviourCircleAtDistance",
        _=>false
    };

    public static int PropellerDiameter(string? blockClass) => blockClass switch
    {
        "Propeller"=>1, "Propeller2m"=>2, "HugePropeller"=>3, _=>0
    };

    // Initial pathing envelope. Never reset an installed manoeuvre's tuned limits on repeat.
    public static Dictionary<string,string> Envelope(string manoeuvre)
    {
        var (land,water,ceiling)=manoeuvre switch
        {
            "ship"=>("0","0","50"),
            "land"=>("0","0","50"),
            "airplane"=>("60","40","600"),
            "hover"=>("20","20","600"),
            "six_axis"=>("5","-50","-5"),
            _=>throw new ArgumentException("Unknown profile manoeuvre.")
        };
        return new() { ["minAltitudeAboveLand"]=land,["minAltitudeAboveWater"]=water,["maxAltitude"]=ceiling };
    }

    public static double HeightSetPoint(double freeboard,int deckY,double localMassY)
    {
        if (!(freeboard>=-1000 && freeboard<=1000) || deckY< -4096 || deckY>4096)
            throw new ArgumentException("Check targetFreeboard and deckY.");
        return Math.Round(freeboard+localMassY-deckY-.5,3);
    }

    public static int[][] Pair(int[] starboard,int diameter,int centre)
    {
        var c=VesselPlans.Cell(starboard);
        if (diameter<1 || diameter>3 || centre< -8192 || centre>8192)
            throw new ArgumentException("Choose a 1, 2 or 3 m diameter and a valid centreline.");
        if (c[0] <= centre+(diameter==3 ? 1 : 0))
            throw new ArgumentException("Choose a starboard anchor whose footprint clears the centreline.");
        // 2m anchors are the lower-left cell. 1m and 3m anchors are centred.
        int shift=diameter==2 ? 1 : 0;
        return new[]{VesselPlans.Cell(new[]{2*centre-c[0]-shift,c[1],c[2]}),(int[])c.Clone()};
    }

    // Invert FtD's increasing, nonlinear draw curve without baking its coefficients into the mod.
    public static double ScaleForBudget(double budget, double maxScale,Func<double,double> power)
    {
        if (double.IsNaN(budget) || double.IsInfinity(budget) || maxScale<=0 || maxScale>100)
            throw new ArgumentException("Invalid power budget.");
        if (budget<=0) return 0;
        if (power(maxScale)<=budget) return maxScale;
        double lo=0,hi=maxScale;
        for(int i=0;i<24;i++)
        {
            double mid=(lo+hi)*.5;
            if (power(mid)<=budget) lo=mid; else hi=mid;
        }
        return Math.Floor(lo*1000)/1000;
    }
}
