using Assets.Scripts;
using Assets.Scripts.Persistence;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class FleetDirectory
{
    public Reply Save(MainConstruct ship,string name,Request? request=null)
    {
        name=CombatRules.BlueprintName(name);
        if (!ship.CreatorDetails.IsMine || ship.Destroyed) return Reply.Fail("Only the local creator can save this live vehicle.");
        var folder=GameFolders.GetPlayerBlueprintFolderOnly();
        var destination=folder.CreateFile(name);
        string path=Path.GetFullPath(destination.TempGetFilePath());
        string root=Root;
        if (folder.IsReadOnly || destination.GetAlternativeSourceId()!=-1 ||
            !string.Equals(path,Path.Combine(root,name+".blueprint"),StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint)!=0)
            return Reply.Fail("Player vehicle folder unavailable or redirected.");
        if (File.Exists(path)) return Reply.Fail("That blueprint already exists. Choose a fresh version name.");
        var bp=BlueprintConverter.Convert(ship,false);
        if (bp==null || bp.IsSubConstructable() || bp.BLP==null || bp.BLP.Length==0)
            return Reply.Fail("No complete vehicle blueprint available.");
        DrivePolicies.TryGetValue(request?.ShipId??"",out var policy);
        var retiring=VehicleExport.Prepare(ship,bp,policy,request);
        bool verifySettings=policy?.View.Compensating>0 || retiring.Length>0;
        int count=bp.CalculateTotalBlockCount();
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
            File.Move(temporary,path); // two-argument Move fails if another writer got there first
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        destination.FileSource.Refresh();
        var saved=destination.Load(true);
        if (saved?.CalculateTotalBlockCount()!=count || verifySettings && !VehicleExport.Same(bp,saved))
            return Reply.Fail("File created but final verification failed. Inspect the library before retrying.");
        if (policy!=null)
        {
            policy.Uncertain=false;
            policy.CommitRetirement(retiring);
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
        return new Reply { Ok=true,Message="Saved and read back "+name+"."+ExportBrief(ship,path),Ships=new[]{
            new ShipReading { Name=name,Blocks=count,FileId=id } } };
    }
}
