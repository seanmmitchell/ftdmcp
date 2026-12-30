using FtdMcp.Core;

public static class AssemblyChecks
{
    private sealed class TestPort : ILivePort
    {
        public string Actor => "captain";
        public string Name(string ship) => "Gale";
        public string? Denied(string ship) => null;
        public Reply Read(Request request) => Reply.Success("Read");
        public readonly List<EditOp> Submitted=[];
        public bool FailTuning;
        public EditStep Check(string ship,EditOp op,string key,ShipRequirements? requirements) =>
            new() { Status=op.Action=="configure" && !Submitted.Any(s=>s.Cell.SequenceEqual(op.Cell))?"invalid":"ready" };
        public EditStep Submit(string ship,EditOp op,string key)
        {
            Submitted.Add(op);
            return new EditStep {Status="pending"};
        }
        public EditStep Verify(string ship,EditOp op,string key) =>
            new() {Status=FailTuning && op.Action=="configure" ? "partial":"verified"};
        public EditStep Undo(string ship,EditOp op,string key) => throw new NotSupportedException();
    }

    private static List<EditOp> Simulate(EditOp[] steps,bool failure)
    {
        var port=new TestPort {FailTuning=failure};
        var live=new LiveEdits(port,new ReceiptStore(null));
        var p=live.Execute(new Request {Action="preview_edit",ShipId="ship",Protocol=LiveEdits.Protocol,Operations=steps});
        if (p.Receipt?.Status!="preview" || !p.Receipt.Steps.Any(s=>s.Status=="deferred"))
            throw new Exception("Assembly did not defer configuration.");
        var result=live.Execute(new Request {Action="apply_edit",ShipId="ship",Protocol=LiveEdits.Protocol,
            OperationId=p.Receipt.OperationId,PreviewId=p.PreviewId,ConfirmSession=true,EditApproved=true});
        if (!result.Ok) throw new Exception(result.Message);
        for (int i=0;i<20;i++) live.Tick(100);
        return port.Submitted;
    }

    public static void Run()
    {
        static void Require(bool value,string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
        }
        static void Invalid(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Unsafe assembly plan accepted.");
        }
        var radio=new AssemblyPiece {Item=Guid.NewGuid(),Rotation=8,Color=7,Cell=[0,0,1],
            Settings=new(){["wirelessChannel"]="3"}};
        var brain=new AssemblyPiece {Item=VesselPlans.Mainframe,Rotation=0,Cell=[0,0,0],
            Settings=new(){["manoeuvre"]="ship",["movement"]="Fleet",["allowReverse"]="True"}};
        var old=new[]{new EditOp {Action="remove",Block=radio.Item.ToString(),Cell=[1,-4,7],ExpectedBlock="rf"},
            new EditOp {Action="remove",Block=brain.Item.ToString(),Cell=[1,-5,7],ExpectedBlock="ai"}};
        int[] at=[0,-3,4];
        var moved=new[]{brain.At(at),radio.At(AssemblyPlan.Translate(radio.Cell,[0,0,0],at))};
        var steps=AssemblyPlan.Steps("main",moved,old,false);
        Require(steps.Select(o=>o.Action).SequenceEqual(["place","configure","place","configure","remove","remove"]),
            "Install and configure before dismantling");
        for (int i=1;i<steps.Length;i++) Require(steps[i].DependsOn.SequenceEqual([steps[i-1].Key]),"Fail-closed chain");
        Require(steps[2].Cell.SequenceEqual([0,-3,5]) && steps[2].Color==7 && steps[2].Rotation==8 &&
            steps[3].Settings!["wirelessChannel"]=="3" && steps[4].ExpectedBlock=="rf","Radio orientation and guard");
        var failed=Simulate(steps,true);
        Require(failed.Count==2 && failed.All(s=>s.Action!="remove"),"Failed tuning must preserve originals");
        var verified=Simulate(steps,false);
        Require(verified.Select(i=>i.Action).SequenceEqual(steps.Select(i=>i.Action)) &&
            verified[2].Color==7 && verified[4].ExpectedBlock=="rf","Scheduler keeps guards and dependencies");
        var overlap=AssemblyPlan.Steps("2",[brain],old,true);
        Require(overlap[2].Action=="place" && overlap[2].DependsOn.Single()==overlap[1].Key &&
            overlap.All(o=>o.Grid=="2"),"Overlap sequence");
        Invalid(()=>AssemblyPlan.Steps("main",[brain],[new EditOp{Action="remove"}],true));
        Invalid(()=>AssemblyPlan.Steps("main",Enumerable.Repeat(brain,81).ToArray(),[],false));
        Invalid(()=>AssemblyPlan.Steps("main",[brain.At([4097,0,0])],[],false));
        var unbound=brain.At([1,2,3]);
        unbound.Settings["shellIndex"]="1";
        Invalid(unbound.Validate);
        Require(AssemblyPlan.TwicePlane(-.5)==-1,"Half-cell planes");
        Invalid(()=>AssemblyPlan.TwicePlane(.25));
        Invalid(()=>AssemblyPlan.TwicePlane(double.NaN));
        var coefficients=new Dictionary<string,string> {["rollScale"]="0.5",["pitchScale"]="0.5",
            ["rightScale"]="-1",["idleAzimuth"]="15",["preferredSide"]="Right",["wirelessChannel"]="2"};
        AssemblyPlan.MirrorSettings(coefficients);
        Require(coefficients["rollScale"]=="-0.5" && coefficients["pitchScale"]=="0.5" &&
            coefficients["rightScale"]=="1" && coefficients["idleAzimuth"]=="-15" &&
            coefficients["preferredSide"]=="Left" && coefficients["wirelessChannel"]=="2","Lateral response reflection");
        var folder=Path.Combine(Path.GetTempPath(),"ftd-assembly-"+Guid.NewGuid().ToString("N"));
        try
        {
            Require(AssemblyLibrary.Names(folder).Length==0,"Empty library");
            Invalid(()=>AssemblyLibrary.Save(folder,"../broken",[brain]));
            Invalid(()=>AssemblyLibrary.Save(folder,"duplicate",[brain,brain]));
            AssemblyLibrary.Save(folder,"Test bridge",[brain,radio]);
            bool refused=false;
            try { AssemblyLibrary.Save(folder,"Test bridge",[radio]); }
            catch (IOException) { refused=true; }
            Require(refused && AssemblyLibrary.Names(folder).SequenceEqual(["Test bridge"]),"Immutable library names");
            var copy=AssemblyLibrary.Load(folder,"Test bridge");
            Require(copy.Length==2 && copy[1].Settings["wirelessChannel"]=="3" && copy[0].Item==brain.Item &&
                copy[1].Color==7 && copy[1].Rotation==8 && copy[1].Cell.SequenceEqual([0,0,1]),"Saved assembly readback");
            using var stream=new MemoryStream();
            Wire.Write(stream,new Request {Action="preview_edit",Operations=steps});
            stream.Position=0;
            var read=Wire.Read<Request>(stream).Operations!;
            Require(read[2].Color==7 && read[4].ExpectedBlock=="rf" && read[3].Settings!["wirelessChannel"]=="3","Assembly wire fields");
        }
        finally
        {
            var library=Path.Combine(folder,"assemblies");
            if (Directory.Exists(library))
            {
                File.Delete(Path.Combine(library,"Test bridge.ftdassembly"));
                Directory.Delete(library);
            }
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
    }
}
