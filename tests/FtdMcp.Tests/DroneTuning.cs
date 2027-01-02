using System.Reflection;

internal static partial class VehicleChecks
{
    // Saving with temporary drive settings: child grids that share a number, docked drones and every readback.
    private static void DroneTuning(Assembly fixture,Assembly mod)
    {
        var helpers=fixture.GetType("DriveFixture",true)!;
        object? Call(string name,params object[] args)=>helpers.GetMethod(name)!.Invoke(null,args);
        object New(string name)=>Activator.CreateInstance(mod.GetType("FtdMcp."+name,true)!)!;
        object? Field(object obj,string name)=>obj.GetType().GetField(name)!.GetValue(obj);
        void Set(object obj,string name,object? value)=>obj.GetType().GetField(name)!.SetValue(obj,value);
        void Put(object obj,string name,object? value)=>obj.GetType().GetProperty(name)!.SetValue(obj,value);
        void Revise(object policy)=>policy.GetType().GetMethod("Revise")!.Invoke(policy,null);
        System.Collections.IList Drives(object policy)=>(System.Collections.IList)Field(policy,"Drives")!;
        string Revision(object policy)
        {
            var view=Field(policy,"View")!;
            return (string)view.GetType().GetProperty("Revision")!.GetValue(view)!;
        }
        object Policy(object grid,string id,params byte[] baseline)
        {
            var policy=New("Mod.DrivePolicy");
            var entry=New("Mod.DrivePolicy+Entry");
            var target=New("Core.DriveTarget");
            Put(target,"Grid",id);
            Put(target,"Cell",new[]{0,0,0});
            Set(entry,"Target",target);
            Set(entry,"Block",Call("Drive",grid,0));
            Set(entry,"Baseline",baseline);
            Drives(policy).Add(entry);
            Revise(policy);
            return policy;
        }
        var directory=New("Mod.FleetDirectory");
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        void Track(object ship,string id,object policy)
        {
            ((System.Collections.IDictionary)directory.GetType().GetField("ids",hidden)!.GetValue(directory)!)[ship]=id;
            ((System.Collections.IDictionary)directory.GetType().GetField("DrivePolicies",hidden)!.GetValue(directory)!)[id]=policy;
        }
        object Request(string id,string? revision)
        {
            var request=New("Core.Request");
            Put(request,"ShipId",id);
            Put(request,"ConfirmSave",true);
            Put(request,"TuningRevision",revision);
            return request;
        }
        string message="";
        bool Save(object ship,string id,string? name,int corruptAt=0,string? revision=null)
        {
            helpers.GetField("Reads")!.SetValue(null,0);
            helpers.GetField("CorruptAt")!.SetValue(null,corruptAt);
            var reply=directory.GetType().GetMethod("Save")!.Invoke(directory,[ship,name,Request(id,revision)])!;
            message=(string?)reply.GetType().GetProperty("Message")!.GetValue(reply)??"";
            return (bool)reply.GetType().GetProperty("Ok")!.GetValue(reply)!;
        }

        // The ship's grid 1 comes before a docked drone that has its own grid 1.
        var carrier=Call("Drives")!;
        var tuned=Policy(Call("Child",carrier,1)!,"1",0,0,0,42);
        var copy=Call("DroneCopy")!;
        mod.GetType("FtdMcp.Mod.VehicleExport",true)!.GetMethod("Prepare")!.Invoke(null,[carrier,copy,tuned,Request("carrier",null)]);
        Check(((byte[])Call("PartData",copy,false)!).SequenceEqual(new byte[]{0,0,0,42}) &&
            ((byte[])Call("PartData",copy,true)!).Length==0,"baseline written to the wrong child grid");

        var library=fixture.GetType("BrilliantSkies.Core.Constants.Get",true)!.GetField("Dir")!;
        var folder=Directory.CreateTempSubdirectory("ftdmcp-drones-");
        string At(string name)=>Path.Combine(folder.FullName,name+".blueprint");
        bool Baseline(string name)=>((byte[])Call("SavedData",At(name))!).SequenceEqual(new byte[]{0,0,0,42});
        try
        {
            library.SetValue(null,folder.FullName);
            // Temporary settings with every drive present: both readbacks still compare them.
            var ship=Call("Drives")!;
            Track(ship,"solo",Policy(ship,"main",0,0,0,42));
            Check(!Save(ship,"solo","Solo",1) && !folder.EnumerateFiles().Any(),"published an unverified baseline");
            Check(!Save(ship,"solo","Solo",2),"accepted a changed baseline after publishing");
            Check(Save(ship,"solo","Solo again") && Baseline("Solo again"),"baseline not saved");

            // A lost drive with unchanged settings but an unverified last adjustment.
            ship=Call("Drives")!;
            var policy=Policy(ship,"main");
            Set(policy,"Uncertain",true);
            Track(ship,"lost",policy);
            Call("LoseDrive",ship,Field(Drives(policy)[0]!,"Block")!,true);
            try { Save(ship,"lost","Lost"); throw new Exception("Retired a drive without review."); }
            catch (TargetInvocationException e) when (e.InnerException is ArgumentException) { }
            Check(!Save(ship,"lost","Lost",1,Revision(policy)) && !File.Exists(At("Lost")) &&
                !Save(ship,"lost","Lost",2,Revision(policy)) && Drives(policy).Count==1 && (bool)Field(policy,"Uncertain")!,
                "failed readback retired a drive or cleared its doubt");
            Check(Save(ship,"lost","Lost again",0,Revision(policy)) && Drives(policy).Count==0 && !(bool)Field(policy,"Uncertain")!,
                "verified save did not settle the lost drive");

            // A docked drone is saved with its current settings, so temporary ones stop the save.
            var mother=Call("Drives")!;
            var middle=Call("Drives")!;
            var drone=Call("Drives")!;
            Call("Dock",mother,middle);
            Call("Dock",middle,drone);
            Set(mother,"blueprintName","Mother");
            Set(drone,"blueprintName","Kite");
            policy=Policy(drone,"main",0,0,0,42);
            Track(drone,"drone",policy);
            Check(!Save(mother,"mother",null) && message.Contains("docked Kite") && !File.Exists(At("Mother")),
                "temporary drone settings became permanent");
            Check(Save(mother,"mother","Mother copy"),"a separate copy leaves docked drones out");
            var entry=Drives(policy)[0]!;
            // The live drive reads back as empty. If it differs from a settled record, the player changed it.
            Set(entry,"Last",new byte[]{0,0,0,7});
            Set(entry,"Baseline",new byte[]{0,0,0,7});
            Check(Save(mother,"mother",null) && File.Exists(At("Mother")),"the player's own drone change blocked saving");
            // The same difference in an unverified record stops the save.
            Set(policy,"Uncertain",true);
            Check(!Save(mother,"mother",null),"unverified drone settings became permanent");
            // Once undone, the live settings match the record and nothing is left to settle.
            Set(entry,"Last",Array.Empty<byte>());
            Set(entry,"Baseline",Array.Empty<byte>());
            Check(Save(mother,"mother",null),"undone drone still blocks saving");
            Set(policy,"Pending","pending");
            Check(!Save(mother,"mother",null),"saved a drone during an adjustment");
            Set(policy,"Pending",null);
            Set(policy,"Uncertain",false);
            Set(entry,"Last",new byte[]{0,0,0,7});
            Check(Save(mother,"mother",null),"restored drone still blocks saving");
            Set(policy,"Uncertain",true);
            Call("LoseDrive",drone,Field(entry,"Block")!,true);
            Check(!Save(mother,"mother",null),"a lost unverified drone drive was ignored");
        }
        finally
        {
            helpers.GetField("CorruptAt")!.SetValue(null,0);
            library.SetValue(null,"");
            folder.Delete(true);
        }
    }
}
