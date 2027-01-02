using System.Reflection;
using System.Text.Json;
using FtdMcp.Core;

internal static partial class VehicleChecks
{
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new Exception("Vehicle profile: "+message);
    }

    internal static void Run()
    {
        foreach (var (profile,mode,name) in new[]{
            ("surface_ship","waterSimple","ShipManoeuvre"),("hydrofoil","waterSimple","ShipManoeuvre"),
            ("submarine","air","ManoeuvreSixAxis"),("aircraft","air","ManoeuvreAirplane"),
            ("hovercraft","air","ManoeuvreHover"),("land","waterSimple","LandManoeuvre")})
        {
            var p=VehicleProfiles.Get(profile);
            Check(p.Helm==mode && VehicleProfiles.MatchesRoutine(p.Manoeuvre,name),profile);
        }
        Check(!VehicleProfiles.MatchesRoutine("ship","LandManoeuvre"),"cross-match");
        Check(VehicleProfiles.HeightSetPoint(1.2,0,-3.5)==-2.8,"freeboard from deck face to COM");
        Check(VehicleProfiles.Envelope("six_axis")["maxAltitude"]=="-5","submerged envelope");
        Check(VehicleProfiles.Pair([4,-6,-32],2,0)[0].SequenceEqual([-5,-6,-32]),"2 m lower left mirror");
        Check(VehicleProfiles.Pair([7,-6,-32],3,3)[0].SequenceEqual([-1,-6,-32]),"3 m offset centre");
        Check(VehicleProfiles.PropellerDiameter("HugePropeller")==3 && VehicleProfiles.PropellerDiameter("Propeller2m")==2,"diameters");
        double PairPower(double n)=>135*n*(1+.5*Math.Max(0,n-1)/3);
        Check(PairPower(4)==810,"Gale pair peak");
        var scale=VehicleProfiles.ScaleForBudget(425,4,PairPower);
        Check(scale>1 && PairPower(scale)<=425 && PairPower(scale+.001)>425,"nonlinear power budget");
        Check(VehicleProfiles.ScaleForBudget(0,4,PairPower)==0,"no reserve");
        Check(VehicleProfiles.ScaleForBudget(820,4,PairPower)==4,"cap at native maximum");
        try { VehicleProfiles.Get("unsupported"); throw new Exception("Invalid profile accepted."); }
        catch (ArgumentException) {}
        try { VehicleProfiles.Pair([1,-6,-37],3,0); throw new Exception("Overlapping propeller footprints accepted."); }
        catch (ArgumentException) {}
    }

    internal static void Adapter(Assembly fixture,Type editor)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        var read=editor.GetMethod("VehicleSettings",flags)!;
        var configure=editor.GetMethod("Configure",flags)!;
        object Create(string type)=>Activator.CreateInstance(fixture.GetType(type,true)!)!;
        object Init(object owner,string key)
        {
            var field=owner.GetType().GetField(key)!;
            var value=Activator.CreateInstance(field.FieldType)!;
            field.SetValue(owner,value);
            return value;
        }
        void Set(object owner,string key,object value)=>owner.GetType().GetField(key)!.SetValue(owner,value);
        // Exercise the actual adapter budget. The fixture has a linear power curve
        // and a 3 m propeller draws 67.5 at scale 1.
        var ship=Create("MainConstruct");
        var energy=Init(ship,"PowerUsageCreationAndFuel");
        Set(energy,"MaxPower",135f);
        Init(energy,"Users");Init(energy,"Creators");
        Init(Init(ship,"StorageRestricted"),"Fuel");
        Set(ship,"iBlockTypeStorage",ship);
        Init(ship,"PropulsionStore");
        var inspector=editor.Assembly.GetType("FtdMcp.Mod.VesselInspector",true)!;
        EditOp[] CheckProposal(string setup,int blocks,string input,int count)
        {
            var craft=fixture.GetType("RemovalFixture",true)!.GetMethod(setup)!.Invoke(null,[blocks]);
            var request=JsonSerializer.Deserialize(input,editor.Assembly.GetType("FtdMcp.Core.Request",true)!)!;
            var result=inspector.GetMethod("Read")!.Invoke(Activator.CreateInstance(inspector),[craft,request])!;
            var reply=JsonSerializer.Deserialize<Reply>(JsonSerializer.Serialize(result))!;
            Check(reply.Ok && reply.Suggested?.Length==count,$"{setup} lost suggestions at {count}. {reply.Message}");
            using var json=JsonDocument.Parse(reply.DataJson!);
            var data=json.RootElement;
            Check((data.GetProperty("Forecast").ValueKind==JsonValueKind.Null)==(count>256),
                $"{setup} forecast boundary {count}");
            Check(data.GetProperty("Warnings").EnumerateArray().Any(w=>w.GetString()!.Contains("Forecast omitted"))==(count>256),
                $"{setup} forecast warning {count}");
            return reply.Suggested!;
        }
        foreach(int count in new[]{255,256,257})
        {
            CheckProposal("WithHydrofoils",count,
                """{"Action":"configure_vehicle","ShipId":"ship","Plan":"hydrofoil","Tuning":{"SurfaceScale":0.5}}""",count);
            var steps=CheckProposal("WithPropellers",count-2,
                """{"Action":"fit_propulsion","ShipId":"ship","Cell":[1,0,-1],"Width":1,"Beam":0}""",count);
            Check(steps.Count(s=>s.Action=="configure" && s.Settings!.ContainsKey("powerScale"))==count-2 &&
                steps.Any(s=>s.Action=="place" && s.Cell.SequenceEqual([-1,0,-1])) &&
                steps.Any(s=>s.Action=="place" && s.Cell.SequenceEqual([1,0,-1])),
                "incomplete propulsion bank or pair at "+count);
        }
        var budgetType=inspector.GetNestedType("DriveBudget",BindingFlags.NonPublic)!;
        var budget=Activator.CreateInstance(budgetType,ship)!;
        var automatic=inspector.GetMethod("DefaultPropellerScale",flags)!;
        object anchor=Activator.CreateInstance(automatic.GetParameters()[1].ParameterType)!;
        Check((double)automatic.Invoke(null,[ship,anchor,3,50d])! == 1d,"placement ignored reserve");
        var edit=budgetType.GetMethod("Edit")!;
        void Forecast(int x,string action,string? scale=null)
        {
            var op=Activator.CreateInstance(edit.GetParameters()[0].ParameterType)!;
            op.GetType().GetProperty("Cell")!.SetValue(op,new[]{x,0,0});
            op.GetType().GetProperty("Action")!.SetValue(op,action);
            if(scale!=null) op.GetType().GetProperty("Settings")!.SetValue(op,new Dictionary<string,string>{{"powerScale",scale}});
            edit.Invoke(budget,[op,action=="remove"?0:3,50d]);
        }
        double Peak()=>(double)budgetType.GetProperty("Planned")!.GetValue(budget)!;
        Forecast(0,"place");
        Check(Peak()==67.5,"automatic forecast disagrees with placement");
        Forecast(0,"replace");
        Check(Peak()==67.5,"replacement charged twice");
        Forecast(1,"place");
        Check(Peak()==67.5 && (int)budgetType.GetProperty("Unfunded")!.GetValue(budget)! == 1,"insufficient power");
        Forecast(0,"replace","0.5");
        Check(Peak()==33.75,"explicit scale ignored");
        Forecast(0,"remove");
        Check(Peak()==0,"removed drive counted");
        DriveRetirement(fixture,editor.Assembly);
        var recordType=editor.Assembly.GetType("FtdMcp.Mod.DrivePolicy+Entry",true)!;
        var entry=Activator.CreateInstance(recordType)!;
        Set(entry,"Baseline",new byte[]{1,2});
        Set(entry,"Last",new byte[]{1,3});
        bool Restored(byte[] bytes)=>(bool)recordType.GetMethod("Restored")!.Invoke(entry,[bytes])!;
        Check(!Restored([4,5]) && !Restored([1,3]),"unrelated settings accepted as restored");
        Check(Restored([1,2]) && !Restored([1,2]) && !(bool)recordType.GetProperty("Changed")!.GetValue(entry)!,
            "exact baseline restoration did not clear compensation");
        Dictionary<string,string> Snapshot(object block)=>(Dictionary<string,string>)read.Invoke(null,[block,null,null])!;
        object[] Plan(object block,Dictionary<string,string> edit)=>
            ((System.Collections.IEnumerable)configure.Invoke(null,[block,edit])!).Cast<object>().ToArray();
        void Invalid(object block,string key,string value)
        {
            try { Plan(block,new(){[key]=value}); }
            catch(TargetInvocationException e) when(e.InnerException is ArgumentException) { return; }
            throw new Exception("Invalid "+key+" accepted.");
        }
        void Execute(object change,string action,string verify)
        {
            ((Action)change.GetType().GetField(action)!.GetValue(change)!)();
            Check(((Func<bool>)change.GetType().GetField(verify)!.GetValue(change)!)(),action);
        }
        void Test(object block,Dictionary<string,string> edit)
        {
            var before=Snapshot(block);
            var steps=Plan(block,edit);
            Check(Snapshot(block).SequenceEqual(before),"preview changed settings");
            foreach(var step in steps) Execute(step,"Apply","IsApplied");
            var after=Snapshot(block);
            foreach(var p in edit) Check(after[p.Key]==p.Value,p.Key+" did not apply");
            foreach(var step in steps.Reverse()) Execute(step,"Restore","IsRestored");
            Check(Snapshot(block).SequenceEqual(before),"settings undo");
        }
        var helm=Create("VehicleController");
        var mode=Init(Init(helm,"Data"),"Type");
        Test(helm,new(){["controllerMode"]="waterSimple"});
        Invalid(helm,"controllerMode","fortress");
        Set(mode,"Locked",true);
        Invalid(helm,"controllerMode","waterSimple");
        var tx=Create("BrilliantSkies.Blocks.Ai.Wireless.AIWirelessTransmitter");
        Init(Init(tx,"Data"),"Channel");
        Test(tx,new(){["wirelessChannel"]="6"});
        Invalid(tx,"wirelessChannel","10");
        var screw=Create("Propeller");
        var drive=Init(screw,"Propulsion");
        var auto=Init(drive,"AutomaticControlType");
        var power=Init(drive,"PowerScale");
        var yaw=Init(drive,"YawScale");
        Set(power,"Max",4f);
        Set(yaw,"Min",-1f); Set(yaw,"Max",1f);
        Test(screw,new(){["powerScale"]="2.5",["yawScale"]="-0.5"});
        Test(screw,new(){["autoControl"]="On"});
        Invalid(screw,"powerScale","NaN"); Invalid(screw,"powerScale","5");
        Invalid(screw,"yawScale","1.01");
        Set(auto,"Us",Enum.Parse(auto.GetType().GetField("Us")!.FieldType,"On"));
        Invalid(screw,"yawScale","0.8");
        Test(screw,new(){["autoControl"]="Off",["yawScale"]="0.8"});
    }
}
