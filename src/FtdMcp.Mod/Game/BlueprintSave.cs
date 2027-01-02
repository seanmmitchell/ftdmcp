using Assets.Scripts;
using Assets.Scripts.Persistence;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class FleetDirectory
{
    // Only the ship being saved gets its baseline drive settings back. Docked drones are written as they are now.
    private string? TunedDrone(MainConstruct ship)
    {
        foreach (var force in ship.GetForce()?.MothershipAndDrone?.AllDrones() ?? Enumerable.Empty<Force>())
        {
            if (force?.C is not { } drone) continue;
            if (ids.TryGetValue(drone,out var id) && DrivePolicies.TryGetValue(id,out var policy))
            {
                policy.ReconcileRestored(drone);
                if (policy.Pending!=null || policy.Uncertain || policy.Drives.Any(d=>d.Changed)) return Label(drone.GetBlueprintName());
            }
            if (TunedDrone(drone) is { } nested) return nested;
        }
        return null;
    }

    // A null name saves the current design: over its own file, or as its first save. A name makes a separate copy.
    public Reply Save(MainConstruct ship,string? requested,Request? request=null)
    {
        if (!ship.CreatorDetails.IsMine || ship.Destroyed) return Reply.Fail("Only the local creator can save this live vehicle.");
        var folder=GameFolders.GetPlayerBlueprintFolderOnly();
        string root=Root;
        // The player can keep designs in subfolders. Look everywhere, as FtD's save screen does.
        var library=Library().Select(s=>files.First(f=>f.Value.id==s.FileId)).ToArray();
        var designs=library.Select(f=>new SavedDesign { Name=f.Value.file.Name }).ToArray();
        int replaced=0;
        var namesakes=new List<(string path,int version)>();
        for (int i=0;i<designs.Length;i++)
        {
            if (!string.Equals(designs[i].Name,ship.GetBlueprintName(),StringComparison.OrdinalIgnoreCase)) continue;
            // Read the file. FtD's own header can be stale on a file created in this session.
            Blueprint? old;
            try { old=library[i].Value.file.Load(true); }
            catch (Exception) { old=null; }
            // A separate copy leaves that file alone, and can be how the player rescues a damaged design.
            if (old==null && requested!=null) continue;
            if (old==null) return Reply.Fail("The saved "+designs[i].Name+" could not be read. Check it in the game before saving.");
            designs[i].Version=old.blueprintVersion;
            replaced=old.CalculateTotalBlockCount();
            namesakes.Add((library[i].Key,old.blueprintVersion));
        }
        bool first=NeverSaved(ship,namesakes);
        var (name,over)=SaveRules.Choose(requested,ship.GetBlueprintName(),ship.GetBlueprintVersion(),first,designs);
        // The first save of a new ship names it. Any other named save is a separate copy.
        bool adopt=requested==null || first;
        var destination=over<0 ? folder.CreateFile(name) : library[over].Value.file;
        string path=Path.GetFullPath(destination.TempGetFilePath());
        if (folder.IsReadOnly || destination.GetAlternativeSourceId()!=-1 ||
            over<0 && !string.Equals(path,Path.Combine(root,name+".blueprint"),StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint)!=0)
            return Reply.Fail("Player vehicle folder unavailable or redirected.");
        if (over<0 && File.Exists(path)) return Reply.Fail("That blueprint already exists. Supply a fresh name.");
        if (adopt && TunedDrone(ship) is { } drone)
            return Reply.Fail("The docked "+drone+" has temporary or unverified drive settings, which this save would make permanent. "+
                "Undo them, or save that vehicle first and promote its tuning if the player wants to keep it.");
        // FtD saves docked drones with the vehicle. Leaving them out would drop them from the saved design.
        var bp=BlueprintConverter.Convert(ship,adopt);
        if (bp==null || bp.IsSubConstructable() || bp.BLP==null || bp.BLP.Length==0)
            return Reply.Fail("No complete vehicle blueprint available.");
        DrivePolicies.TryGetValue(request?.ShipId??"",out var policy);
        var retiring=VehicleExport.Prepare(ship,bp,policy,request);
        bool verifySettings=policy?.View.Compensating>0 || retiring.Length>0;
        // Count the revision as FtD does: one version per save with changes, and the file itself is unchanged.
        if (adopt && ship.designChanged) bp.blueprintVersion=ship.GetBlueprintVersion()+1;
        bp.designChanged=false;
        int count=bp.CalculateTotalBlockCount();
        // FtD's save screen has the same minimum, to keep a fragment from replacing a whole ship.
        if (over>=0 && count<=30 && replaced>count)
            return Reply.Fail($"This ship has only {count} blocks and the saved {name} has {replaced}. Save over it in the game if that is intended.");
        var model=BlueprintFileModelHelp.GenerateBlueprintFileModel(bp,name);
        var stage=folder.CreateFile("FtdMcp"+Guid.NewGuid().ToString("N"));
        string temporary=Path.GetFullPath(stage.TempGetFilePath());
        if (!temporary.StartsWith(root,StringComparison.OrdinalIgnoreCase) || File.Exists(temporary))
            return Reply.Fail("Staging file unavailable.");
        try
        {
            // Native model contains the final vehicle name, even while read back under a temporary filename.
            if (!stage.FileSource.SaveData(model,default,default)) return Reply.Fail("FtD could not write the temporary blueprint.");
            stage.FileSource.Refresh();
            var staged=stage.Load(true);
            if (verifySettings && !VehicleExport.Same(bp,staged))
                return Reply.Fail("Drive baseline or geometry readback mismatch. No blueprint published.");
            if (staged?.CalculateTotalBlockCount()!=count || model.SavedTotalBlockCount!=count)
                return Reply.Fail("Native readback count mismatch. No blueprint published.");
            if (over<0) File.Move(temporary,path); // two-argument Move fails if another writer got there first
            // The native save keeps the file it replaces as .blueprint_backup.
            else if (!destination.Save(bp)) return Reply.Fail("FtD could not save over "+name+". Check the library before retrying.");
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        destination.FileSource.Refresh();
        var saved=destination.Load(true);
        if (saved?.CalculateTotalBlockCount()!=count || verifySettings && !VehicleExport.Same(bp,saved))
            return Reply.Fail("File written but final verification failed. Inspect the library before retrying."+
                (over<0 ? "" : " FtD keeps the previous file beside it as .blueprint_backup."));
        if (policy!=null)
        {
            policy.Uncertain=false;
            policy.CommitRetirement(retiring);
        }
        writers[path]=(ship,File.GetLastWriteTimeUtc(path));
        if (adopt)
        {
            if (name!=ship.GetBlueprintName()) ship.GetForce().ChangeNameAndFlowDown(name);
            ship.NotifySaved(name);
            unsaved.Remove(ship);
        }
        if (policy!=null && request?.PromoteTuning==true)
        {
            foreach (var d in policy.Drives.Where(d=>d.Changed))
            {
                d.Baseline=d.Last;
                d.Power=d.Block.Propulsion.PowerScale.Us;
            }
            policy.Revise();
            policy.Pause("Tuning promoted. Approve a new plan for the changed baseline.");
        }
        var id=Guid.NewGuid().ToString("N");
        files[path]=(destination,id,File.GetLastWriteTimeUtc(path));
        return new Reply { Ok=true,Message=(over<0 ? "Saved and read back "+name+"." :
            $"Saved over {name}, now version {saved.blueprintVersion}, and read it back. FtD keeps the previous file as a backup.")+ExportBrief(ship,path),Ships=new[]{
            new ShipReading { Name=name,Blocks=count,FileId=id } } };
    }
}
