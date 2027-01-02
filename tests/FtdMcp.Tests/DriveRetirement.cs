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
        object Request(string? revision,bool promote,bool confirm)
        {
            var request=New("Core.Request");
            request.GetType().GetProperty("ShipId")!.SetValue(request,"test");
            request.GetType().GetProperty("ConfirmSave")!.SetValue(request,confirm);
            request.GetType().GetProperty("PromoteTuning")!.SetValue(request,promote);
            request.GetType().GetProperty("TuningRevision")!.SetValue(request,revision);
            return request;
        }
        object Prepare(string? revision=null,bool promote=false,bool confirm=true) =>
            prepare.Invoke(null,[ship,copy,policy,Request(revision,promote,confirm)])!;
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
        Call("Large",ship);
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
        Prepare(reviewed);
        Check(drives.Count==3 && Count()==3 && Revision()==reviewed,"records retired before file readback");
        Check(((byte[])Field(copy,"BlockData")).SequenceEqual(new byte[]{0,0,0,42}),
            "surviving baseline lost or applied to a replacement");
        var directory=New("Mod.FleetDirectory");
        var policies=directory.GetType().GetField("DrivePolicies",BindingFlags.Instance|BindingFlags.NonPublic)!;
        ((System.Collections.IDictionary)policies.GetValue(directory)!).Add("test",policy);
        bool Save(string? name,int corruptAt,string revision)
        {
            helpers.GetField("Reads")!.SetValue(null,0);
            helpers.GetField("CorruptAt")!.SetValue(null,corruptAt);
            var result=directory.GetType().GetMethod("Save")!.Invoke(directory,
                [ship,name,Request(revision,false,true)])!;
            return (bool)result.GetType().GetProperty("Ok")!.GetValue(result)!;
        }
        var library=fixture.GetType("BrilliantSkies.Core.Constants.Get",true)!.GetField("Dir")!;
        var folder=Directory.CreateTempSubdirectory("ftdmcp-save-");
        string At(string name)=>Path.Combine(folder.FullName,name+".blueprint");
        byte[] Saved(string name)=>(byte[])Call("SavedData",At(name))!;
        try
        {
            library.SetValue(null,folder.FullName);
            Check(!Save("Stage",1,reviewed) && !folder.EnumerateFiles().Any() && drives.Count==3 &&
                Revision()==reviewed,"staging failure retired records or published a file");
            Check(!Save("Final",2,reviewed) && File.Exists(At("Final")) &&
                drives.Count==3 && Revision()==reviewed,"final readback failure retired records");
            // Saving over a design also reads the file it will replace.
            Set(ship,"blueprintName","Final");
            Check(!Save(null,2,reviewed) && !File.Exists(At("Final")+"_backup") && drives.Count==3 &&
                Revision()==reviewed,"staging failure replaced the design or retired records");
            Check(!Save(null,3,reviewed) && File.Exists(At("Final")+"_backup") && drives.Count==3 &&
                Revision()==reviewed,"failed readback after saving over a design retired records");
            Check(Save("Success",0,reviewed) && Saved("Success").SequenceEqual(new byte[]{0,0,0,42}),
                "verified export did not save the surviving baseline");
            Check(drives.Count==1 && drives[0]==survivor && Count()==1 && Revision()!=reviewed &&
                Field(survivor,"Block")!=replacement,"retired the wrong drives");
            Refused(reviewed);
            copy=Call("DriveCopy")!;
            Prepare(Revision(),promote:true);
            Check(((byte[])Field(copy,"BlockData")).Length==0,"remaining promotion failed");

            Call("LoseDrive",ship,Field(survivor,"Block"),true);
            string previous=Revision();
            Check(Refused(previous).Contains("main [0,0,0]") && Revision()!=previous,"last missing drive");
            Check(Save(null,0,Revision()) && Saved("Final").Length==0,"saving over the design kept a lost drive's settings");
            Check(drives.Count==0 && Count()==0,"lost final drive still blocks new tuning plans");
            Prepare();
        }
        finally
        {
            library.SetValue(null,"");
            folder.Delete(true);
        }
    }
}
