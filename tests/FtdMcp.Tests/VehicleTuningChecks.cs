using FtdMcp.Core;

internal static class VehicleTuningChecks
{
    internal static void Run()
    {
        void Check(bool ok,string name)
        {
            if (!ok) throw new Exception("Drive tuning: "+name);
        }
        void Invalid(Action check)
        {
            try { check(); }
            catch(ArgumentException) { return; }
            throw new Exception("Invalid policy accepted.");
        }
        var pair=VehicleProfiles.Pair([4,-2,-40],2,0);
        double port=DriveMix.Yaw(-pair[0][0]-.5,4.5,.6,1);
        double starboard=DriveMix.Yaw(-pair[1][0]-.5,4.5,.6,1);
        Check(port==.6 && starboard==-.6,"2 m pair has opposite responses");
        Check(DriveMix.Yaw(-2,4,.6,2)==-.15,"inner stacked pair");
        Check(DriveMix.Yaw(0,4,.6,1)==0,"centerline");
        Check(DriveMix.WrappedRate(358,2,2)==2 && DriveMix.WrappedRate(2,358,2)==-2,"wrapped heading");
        var trial=new VesselTrial();
        for (int i=0;i<21;i++)
            trial.Observe(i*.5,1,new VesselSample { Heading=(358+i)%360, Steering=1, SignedSpeed=-3, Altitude=-5+i*.5 });
        var window=trial.Window();
        Check(window.Complete && window.TurnRateMean==2 && window.StarboardInputSamples==21 &&
            window.PortInputSamples==0 && window.AltitudeSpan==10 && window.SignedSpeedMean==-3,"handling evidence");
        var end=DriveMix.BudgetFactor(64,.25,1,x=>100*x*x);
        Check(end<=.8 && end>.799,"nonlinear budget");
        Check(DriveMix.BudgetFactor(1,.7,1,x=>100*x)==.7,"minimum bound");
        foreach(var profile in new[]{"surface_ship","hydrofoil","submarine","aircraft","hovercraft","land"})
        {
            var plan=new AdaptivePlan { Profile=profile,Drives=[new(){Cell=[1,2,3]}] };
            plan.Validate();
            using var wire=new MemoryStream();
            Wire.Write(wire,new Request { AdaptivePlan=plan, Tuning=new VehicleTune { YawAssist=.7 } });
            wire.Position=0;
            var loaded=Wire.Read<Request>(wire);
            Check(loaded.AdaptivePlan!.Profile==profile && loaded.Tuning!.YawAssist==.7,"request roundtrip");
            plan.MaxYawAssist=double.NaN;
            Invalid(plan.Validate);
        }
        Invalid(new VehicleTune { SurfaceScale=1.1 }.Validate);
        Invalid(new VehicleTune { PowerLimit=double.PositiveInfinity }.Validate);
        Invalid(new AdaptivePlan { Profile="surface_ship", Drives=[new(){Cell=[1,2,3]},new(){Cell=[1,2,3]}] }.Validate);
        Invalid(new AdaptivePlan { Profile="submarine", Drives=[] }.Validate);
        Invalid(new DesignBrief { LockedDrives=[new(){Cell=[10,20]}] }.Validate);
        var cell=new DriveTarget { Grid="main",Cell=[1,2,3] };
        Check(cell.At(null,[1,2,3]) && !cell.At("2",[1,2,3]),"grid-specific lock");
        var child=new DriveTarget { Grid="042",Cell=[1,2,3] };
        new DesignBrief { LockedDrives=[child] }.Validate();
        Check(child.Grid=="42" && child.At("42",cell.Cell),"canonical child for locks, selection and export");
        foreach (var alias in new[]{"042"," 42 ","+42"})
        {
            Check(child.At(alias,cell.Cell),"aliased edit must respect a child lock");
            Invalid(new AdaptivePlan { Profile="surface_ship",Drives=[new(){Grid="42",Cell=cell.Cell},
                new(){Grid=alias,Cell=cell.Cell}] }.Validate);
        }
        Check(!child.At("43",cell.Cell) && !child.At("@42",cell.Cell) && !child.At("42",[1,2,4]) &&
            !cell.At("0",cell.Cell) && cell.At("",cell.Cell),"different child, reference, cell and main grid");
        var paddedZero=new string('0',80);
        var zero=new DriveTarget { Grid=paddedZero,Cell=cell.Cell };
        Check(zero.Grid=="0" && zero.At("00",cell.Cell) && zero.At(paddedZero,cell.Cell),"zero child ID at length limit");
        Invalid(new AdaptivePlan { Profile="surface_ship",Drives=[zero,new(){Grid="0",Cell=cell.Cell}] }.Validate);
        Invalid(new DriveTarget { Grid="@42",Cell=cell.Cell }.Validate);
        Invalid(new DriveTarget { Grid=new string('0',81),Cell=cell.Cell }.Validate);
    }
}
