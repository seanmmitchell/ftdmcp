using BrilliantSkies.Core;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.FromTheDepths.Game.Battle;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Avatar.Build.UndoRedo;
using BrilliantSkies.Ftd.Constructs.Modules.All.Decorations;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Modding.Types;
using BrilliantSkies.Ui.Displayer;
using FtdMcp.Core;
using NetInfrastructure;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class Designer : ILiveGroupPort, IGroupUndoPort, IIdentityPort, IHistoryPort, ISimulationClock
{
    double ISimulationClock.GameSeconds => Time.time;
    bool ILiveGroupPort.TrySubmitGroup(string id,EditOp[] ops,string[] keys,out EditStep[] results,int? maxPumps)
    {
        var ship=Resolve(id);
        var brief=directory.ActiveBrief(id);
        if (brief?.Limits?.MaxPumps is int cap) maxPumps=Math.Min(maxPumps??cap,cap);
        if (!editor.TrySubmitGroup(ship,ops,keys,out results,brief?.MinimumPowerReservePercent??0,maxPumps)) return false;
        foreach (var step in results) vessels.AfterCommand(ship,step);
        return true;
    }

    bool IGroupUndoPort.TryUndoGroup(string id,EditOp[] ops,string[] keys,out EditStep[] results)
    {
        var ship=Resolve(id);
        if (!editor.TryUndoGroup(ship,ops,keys,out results,directory.ActiveBrief(id))) return false;
        foreach (var step in results) vessels.AfterCommand(ship,step);
        return true;
    }

    string? IIdentityPort.FreezeBlock(string id,EditOp op) => editor.FreezeBlock(Resolve(id),op);
    void IHistoryPort.Release(string[] keys) => editor.Release(keys);
}

internal sealed partial class NativeEditor
{
    internal static bool CanBatch(EditOp op,EditStep check)
    {
        // A native check for one root cannot establish the shared material budget.
        // Free builds and settings have zero cost and need no supply reading.
        if (check.Cost>0 && !(check.AvailableMaterials>=check.Cost)) return false;
        // Keep grid creation, drive budgeting, pumps and network-wide changes serial.
        // The scheduler has already checked the block and validated the setting values.
        if (op.Action=="configure")
            return op.Settings is { Count:>0 } && op.Settings.Keys.All(k=>k is
                "name" or "weaponSlotMask" or "requiredAccuracy" or "firingDelay" or "idleAzimuth" or
                "idleElevation" or "rotationSpeedLimit" or "lockAzimuth" or "lockElevation" or
                "priority" or "maximumFireRate" or "pidGain" or "pidIntegral" or "pidDerivative");
        if (op.Action!="place" || op.Block==null) return false;
        var item=VesselInspector.Resolve(op.Block);
        return item.ItemType==enumItemType.block &&
            item.ExtraSettings.StructuralComponent && !Authority.Pump(item) &&
            VehicleProfiles.PropellerDiameter(item.Code?.ClassName)==0;
    }

    internal void Release(string[] keys)
    {
        foreach (var key in keys) records.Remove(key);
    }

    internal string? FreezeBlock(MainConstruct ship,EditOp op)
    {
        if (op.Cell?.Length!=3 || op.Grid?.StartsWith("@",StringComparison.Ordinal)==true) return null;
        var grid=ResolveGrid(ship,op,"");
        if (grid==null) return null;
        var p=new Vector3i(op.Cell[0],op.Cell[1],op.Cell[2]);
        var b=grid.AllBasicsRestricted.GetBlockViaLocalPosition(p);
        if (b==null || !b.IsAlive || b.IsDeleted || b.LocalPosition!=p ||
            !ReferenceEquals(b.GetConstructableOrSubConstructable(),grid)) return null;
        return AssemblyRevision(b);
    }

    // FtD 4.4.5 EraseAreaCommand scans an inclusive cuboid of root anchors. We inspect
    // every occupied cell in the cuboid as well, refusing even a clipped unrelated beam.
    internal static bool ExactEraseArea(AllConstruct grid,Block[] roots,out Vector3i lo,out Vector3i hi)
    {
        lo=hi=default;
        if (roots.Length<2) return false;
        var approved=new HashSet<Block>(roots);
        if (approved.Count!=roots.Length) return false;
        lo=new Vector3i(roots.Min(b=>b.LocalPosition.x),roots.Min(b=>b.LocalPosition.y),roots.Min(b=>b.LocalPosition.z));
        hi=new Vector3i(roots.Max(b=>b.LocalPosition.x),roots.Max(b=>b.LocalPosition.y),roots.Max(b=>b.LocalPosition.z));
        if ((long)(hi.x-lo.x+1)*(hi.y-lo.y+1)*(hi.z-lo.z+1)>8192) return false;
        var seen=new HashSet<Block>();
        var basics=grid.AllBasicsRestricted;
        for (int z=lo.z;z<=hi.z;z++)
        for (int y=lo.y;y<=hi.y;y++)
        for (int x=lo.x;x<=hi.x;x++)
        {
            var pos=new Vector3i(x,y,z);
            if (basics.GetSubConstructableViaLocalPosition(pos)!=null ||
                grid.DecorationsRestricted.GetDecorations(pos,out var decos) && decos.Count>0) return false;
            var block=basics.GetBlockViaLocalPosition(pos);
            if (block==null) continue;
            if (!approved.Contains(block) || !Stable(block) || !ReferenceEquals(block.GetConstructableOrSubConstructable(),grid))
                return false;
            if (block.LocalPosition==pos) seen.Add(block);
        }
        return seen.SetEquals(approved);
    }

    // The armor refitter searches the entire craft including subconstructs. Never
    // infer its selection from count, color or material. Compare the native plan.
    private static bool ExactRefit(ArmorRefitPlan plan, AllConstruct grid, Change[] changes)
    {
        if (plan==null || plan.OutOfMaterial || plan.BlockCount!=changes.Length) return false;
        var remaining=changes.ToDictionary(c=>c.Position);
        foreach (var group in plan.Groups)
        {
            if (group.Decorations.Count!=0 || group.Mimics.Count!=0) return false;
            if (group.Blocks.Count==0) continue;
            if (!group.Construct.TryGet(out var actual,grid.Main) || !ReferenceEquals(actual,grid)) return false;
            foreach (var b in group.Blocks)
            {
                if (!remaining.TryGetValue(b.Position,out var c) ||
                    !ReferenceEquals(Current(c),c.Before) || b.Original.Item.ComponentId.Guid!=c.BeforeItem!.ComponentId.Guid ||
                    b.Refit.Item.ComponentId.Guid!=c.Item.ComponentId.Guid ||
                    b.Original.Color!=c.Color || b.Refit.Color!=c.Color || Quats.QuaternionToIndex(b.Rotation)!=c.Rotation)
                    return false;
                remaining.Remove(b.Position);
            }
        }
        return remaining.Count==0;
    }

    private ArmorRefitVariants? refitVariants;

    private ICommand? GroupCommand(Change[] changes,Block[] roots)
    {
        var first=changes[0];
        if (first.Action=="remove")
            return ExactEraseArea(first.Grid,roots,out var lo,out var hi)
                ? new EraseAreaCommand(first.Grid,lo,hi,MirrorSet.none) : null;

        // Only ordinary uncustomised hull material changes are eligible. The normal
        // command path remains available for settings, changed orientation and shape.
        if (changes.Any(c=>!c.Step.Reversible || c.Color!=first.Color ||
            Quats.QuaternionToIndex(c.BeforeRotation)!=c.Rotation || !c.Item.ExtraSettings.StructuralComponent))
            return null;
        var variants=refitVariants??=ArmorRefitVariants.FromLoadedItems();
        var from=variants.MaterialOf(first.BeforeItem!);
        var to=variants.MaterialOf(first.Item);
        if (from<0 || from>=(int)BlockMaterial.NumberOfEntries || to<0 || to>=(int)BlockMaterial.NumberOfEntries ||
            from==to || changes.Any(c=>variants.MaterialOf(c.BeforeItem!)!=from || variants.MaterialOf(c.Item)!=to))
            return null;
        var request=new ArmorRefitRequest(first.Ship,(BlockMaterial)from,(BlockMaterial)to,
            first.Color,first.Color,changes.Length,false);
        return ExactRefit(ArmorRefitter.Plan(request),first.Grid,changes) ? new ArmorRefitCommand(request) : null;
    }

    // Individual checks see the same starting pump count. Count increases together,
    // without relying on a simultaneous removal that might fail or arrive later.
    private static bool FitsPumpLimit(Change[] changes,int current,int limit) =>
        changes.Count(c=>c.Before is not AirPump && Authority.Pump(c.Item))<=limit-current;

    // False is a clean handoff to ordinary dispatch. Once any native write is attempted,
    // never return false, even on an interrupted callback or incomplete result.
    internal bool TrySubmitGroup(MainConstruct ship,EditOp[] ops,string[] keys,out EditStep[] results,double reserve,int? maxPumps)
    {
        results=Array.Empty<EditStep>();
        if (ops.Length<2 || ops.Length>LiveOptions.Current.MaxGroup || keys.Length!=ops.Length ||
            keys.Distinct(StringComparer.Ordinal).Count()!=keys.Length || keys.Any(records.ContainsKey) ||
            ops[0].Action is not ("remove" or "replace") ||
            ops.Any(o=>o.Action!=ops[0].Action || o.Settings?.Count>0)) return false;
        var changes=new Change[ops.Length];
        ICommand? command;
        try
        {
            for (int i=0;i<ops.Length;i++)
            {
                var op=ops[i];
                var c=changes[i]=Prepare(ship,op,keys[i],reserve);
                if (c.Step.Status!="ready" || c.Before==null || !ReferenceEquals(c.Grid,changes[0].Grid) ||
                    op.ExpectedRevision!=null && op.ExpectedRevision!=c.Step.Revision) return false;
            }
            if (ops[0].Action=="replace" && maxPumps is int cap &&
                !FitsPumpLimit(changes,ship.iBlockTypeStorage.AirPumpStore.Count,cap)) return false;
            var grid=changes[0].Grid;
            var roots=changes.Select(c=>c.Before!).ToArray();
            // A pair of bridges might each be safe to remove alone, but not together.
            CheckRemoval(grid,roots);
            double gross=changes.Sum(c=>c.Step.Cost);
            if (gross>0 && changes.Any(c=>(Authority.MaterialsAt(ship,grid.SafeLocalToGlobal(c.Position))??0)<gross))
                return false;
            command=GroupCommand(changes,roots);
        }
        catch (Exception) { return false; }

        if (command==null)
        {
            // Arbitrary cells cannot be expressed by a broad native selector. Issue
            // separately owned commands in one bounded turn and settle connectivity
            // together. Submit rechecks identity, support and resource cost each time.
            results=new EditStep[ops.Length];
            bool stop=false;
            for (int i=0;i<ops.Length;i++)
            {
                if (stop) { results[i]=changes[i].Result("skipped","A preceding command was interrupted."); continue; }
                try
                {
                    var c=changes[i];
                    if (!ReferenceEquals(Current(c),c.Before) || State(c.Before!)!=c.BeforeState)
                    {
                        results[i]=c.Result("skipped","The original target changed during group dispatch.");
                        stop=true;
                        continue;
                    }
                    var result=results[i]=Submit(ship,ops[i],keys[i],reserve);
                    if (result.Status is "invalid" or "waiting_materials") result.Status="skipped";
                    if (result.Status!="pending" || !Applied(records[keys[i]])) stop=true;
                }
                catch (Exception e)
                {
                    results[i]=changes[i].Result("unknown","Interrupted command. Inspect before retrying. "+e.Message);
                    stop=true;
                }
            }
            return true;
        }

        var id=Guid.NewGuid().ToString("N");
        try
        {
            for (int i=0;i<changes.Length;i++)
            {
                var c=changes[i];
                c.Command=command;
                c.Owner=NetSys.System?.MyConnection;
                c.Frame=Time.frameCount;
                c.Step.Group=id;
                c.GroupSize=changes.Length;
                records.Add(keys[i],c);
            }
            command.Apply();
            if (!ReferenceEquals(ship.undoRedo.Container.GetCurrentCommand(),command))
                throw new InvalidOperationException("FtD did not record the requested group.");
            foreach (var c in changes)
            {
                CaptureAfter(c);
                c.LocalAfter=LocalRevision(c);
            }
            if (changes.Any(c=>!c.Step.Reversible || !Applied(c)))
                foreach (var c in changes) c.Step.Reversible=false;
            results=changes.Select(c=>c.Result("pending","Submitted "+command.GetType().Name+". Waiting for connectivity.")).ToArray();
        }
        catch (Exception ex)
        {
            results=changes.Select(c=>c.Result("unknown","Native group interrupted. Inspect before retrying. "+ex.Message)).ToArray();
        }
        return true;
    }

    internal bool TryUndoGroup(MainConstruct ship,EditOp[] ops,string[] keys,out EditStep[] results,DesignBrief? brief)
    {
        results=Array.Empty<EditStep>();
        if (keys.Length<2 || keys.Length!=ops.Length || keys.Distinct(StringComparer.Ordinal).Count()!=keys.Length)
            return false;
        var changes=new Change[keys.Length];
        try
        {
            var module=ship.undoRedo;
            var command=module.Container.GetCurrentCommand();
            if (command==null || command.Next!=null || !module.CanUndo() ||
                !InstanceSpecification.i.Header.IsSinglePlayerDesigner && BattleOrchestrator.Active ||
                GuiDisplayBase.GetBaseSingleton()?.IsTypeShowingOrInStack(typeof(MultiDecorationEditor))==true)
                return false;
            for (int i=0;i<keys.Length;i++)
            {
                if (!records.TryGetValue(keys[i],out var c) || c.GroupSize!=keys.Length ||
                    !ReferenceEquals(command,c.Command) || !ReferenceEquals(command.Owner,c.Owner) ||
                    !c.Confirmed || c.Reversing || !c.Step.Reversible || !SameGrid(c,ship) ||
                    !Applied(c) || !ParametersMatch(c) || LocalRevision(c)!=c.LocalAfter ||
                    UndoConflict(c,brief)!=null) return false;
                CheckAuthority(ship,c.Grid,c.Cells);
                CheckUnlocked(ship,c.BeforeItem!);
                if (!BuildChecks.CanIPlaceHere(c.Grid,c.Position,c.BeforeRotation,c.BeforeItem!) ||
                    !BuildChecks.CheckWithBlockWhetherItCanBePlaced(c.BeforeItem!,c.Grid) ||
                    !BuildChecks.CheckResourceCost(ship.Team,c.Grid.SafeLocalToGlobal(c.Position),c.BeforeItem!)) return false;
                changes[i]=c;
            }
            if (changes[0].Action=="replace") CheckRemoval(changes[0].Grid,changes.Select(c=>c.After!).ToArray());
            if (!Authority.IsFreeBuild(ship))
            {
                var gross=changes.Sum(c=>(double)c.BeforeItem!.GetInventoryMaterialCostWithResources());
                if (changes.Any(c=>(Authority.MaterialsAt(ship,c.Grid.SafeLocalToGlobal(c.Position))??0)<gross)) return false;
            }
        }
        catch (Exception) { return false; }

        try
        {
            foreach (var c in changes) { c.Reversing=true; c.Frame=Time.frameCount; }
            ship.undoRedo.Undo();
            results=changes.Select(c=>c.Result("pending","Verifying the native group reversal.")).ToArray();
        }
        catch (Exception e)
        {
            results=changes.Select(c=>c.Result("unknown","Group reversal interrupted. "+e.Message)).ToArray();
        }
        return true;
    }
}
