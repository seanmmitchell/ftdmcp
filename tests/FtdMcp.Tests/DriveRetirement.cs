using System.Reflection;

internal static partial class VehicleChecks
{
    private static void DriveRetirement(Assembly fixture,Assembly mod)
    {
        var helpers=fixture.GetType("DriveFixture",true)!;
        object? Call(string name,params object[] args)=>helpers.GetMethod(name)!.Invoke(null,args);
        object New(string name)=>Activator.CreateInstance(mod.GetType("FtdMcp."+name,true)!)!;
        object Field(object obj,string name)=>obj.GetType().GetField(name)!.GetValue(obj)!;
        void Set(object obj,string name,object? value)=>obj.GetType().GetField(name)!.SetValue(obj,value);
        var ship=Call("Drives")!;
        var policy=New("Mod.DrivePolicy");
        var drives=(System.Collections.IList)Field(policy,"Drives");
        var view=Field(policy,"View");
        string Revision()=>(string)view.GetType().GetProperty("Revision")!.GetValue(view)!;
        int Count()=>(int)view.GetType().GetProperty("Compensating")!.GetValue(view)!;
        void Track(int x)
        {
            var entry=New("Mod.DrivePolicy+Entry");
            var target=New("Core.DriveTarget");
            target.GetType().GetProperty("Cell")!.SetValue(target,new[]{x,0,0});
            Set(entry,"Target",target);
            Set(entry,"Block",Call("Drive",ship,x)!);
            Set(entry,"Baseline",new byte[]{0,0,0,(byte)(42+x)});
            drives.Add(entry);
        }
        Track(0); Track(1); Track(2);
        Set(policy,"Active",true);
        policy.GetType().GetMethod("Revise")!.Invoke(policy,null);
        var survivor=drives[0]!;
        var one=Field(drives[1]!,"Block");
        var two=Field(drives[2]!,"Block");
        var prepare=mod.GetType("FtdMcp.Mod.VehicleExport",true)!.GetMethod("Prepare")!;
        var copy=Call("DriveCopy")!;
        object Prepare(string? revision=null,bool promote=false,bool confirm=true)
        {
            var request=New("Core.Request");
            request.GetType().GetProperty("ConfirmSave")!.SetValue(request,confirm);
            request.GetType().GetProperty("PromoteTuning")!.SetValue(request,promote);
            request.GetType().GetProperty("TuningRevision")!.SetValue(request,revision);
            return prepare.Invoke(null,[ship,copy,policy,request])!;
        }
        string Refused(string? revision=null,bool promote=false,bool confirm=true)
        {
            try { Prepare(revision,promote,confirm); }
            catch(TargetInvocationException e) when(e.InnerException is ArgumentException reason) { return reason.Message; }
            throw new Exception("Unexpected export without a current retirement review.");
        }

        string start=Revision();
        Call("LoseDrive",ship,two,false);
        Check(Refused().Contains("still on the ship") && Revision()==start,"damaged drive offered for retirement");
        Call("LoseDrive",ship,two,true);
        Set(policy,"Pending","pending");
        Check(Refused().Contains("Wait") && Revision()==start,"pending export");
        Set(policy,"Pending",null);
        string message=Refused();
        string first=Revision();
        Check(message.Contains("main [2,0,0]") && message.Contains(first) && first!=start &&
            !(bool)Field(policy,"Active"),"missing drive did not pause and request review");
        Refused(start);
        Refused(first,true);
        Refused(first,confirm:false);
        Call("LoseDrive",ship,one,true);
        var replacement=Call("Drive",ship,1)!;
        Check(Refused(first).Contains("main [1,0,0]") && first!=Revision(),"stale retirement accepted");
        string reviewed=Revision();
        var retiring=Prepare(reviewed);
        Check(drives.Count==3 && Count()==3 && Revision()==reviewed,"records retired before file readback");
        Check(((byte[])Field(copy,"BlockData")).SequenceEqual(new byte[]{0,0,0,42}),
            "surviving baseline lost or applied to a replacement");
        policy.GetType().GetMethod("CommitRetirement")!.Invoke(policy,[retiring]);
        Check(drives.Count==1 && drives[0]==survivor && Count()==1 && Revision()!=reviewed &&
            Field(survivor,"Block")!=replacement,"retired the wrong drives");
        Refused(reviewed);
        copy=Call("DriveCopy")!;
        Prepare(Revision(),promote:true);
        Check(((byte[])Field(copy,"BlockData")).Length==0,"remaining promotion failed");

        Call("LoseDrive",ship,Field(survivor,"Block"),true);
        string previous=Revision();
        Check(Refused(previous).Contains("main [0,0,0]") && Revision()!=previous,"last missing drive");
        var last=Prepare(Revision());
        policy.GetType().GetMethod("CommitRetirement")!.Invoke(policy,[last]);
        Check(drives.Count==0 && Count()==0,"lost final drive still blocks new tuning plans");
        Prepare();
    }
}
