using BrilliantSkies.Core.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private Reply AssemblyTools(MainConstruct ship,AllConstruct grid,Request r)
    {
        try { return PlanAssembly(ship,grid,r); }
        catch (IOException) { return Reply.Fail("Assembly file inaccessible or already exists. List names, then choose a fresh one."); }
        catch (UnauthorizedAccessException) { return Reply.Fail("The local assembly library is unavailable."); }
        catch (System.Runtime.Serialization.SerializationException) { return Reply.Fail("Malformed assembly file."); }
    }

    private static Reply PlanAssembly(MainConstruct ship,AllConstruct grid,Request r)
    {
        string root=Path.GetDirectoryName(Wire.Endpoint)!;
        if (r.Action=="list_assemblies")
        {
            var names=AssemblyLibrary.Names(root).Where(n=>n.IndexOf(r.Query??"",StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            return Data("Local MCP assemblies. Use stamp_assembly to plan a copy.",
                new { Total=names.Length, Names=names.Skip(r.Offset).Take(PageSize).ToArray() },Next(r.Offset,names.Length));
        }

        var original=Array.Empty<Block>();
        var pieces=Array.Empty<AssemblyPiece>();
        var gridId=GridId(grid);
        var origin=new int[3];
        bool mirrorOps=r.Action=="mirror_edit" && r.Operations!=null;
        if (!mirrorOps && r.Action!="stamp_assembly")
        {
            origin=VesselPlans.Cell(r.Min);
            original=ReadAssembly(grid,new RemovalSelection { Min=origin,Max=VesselPlans.Cell(r.Max),AllBlocks=true },AssemblyPlan.Limit);
            pieces=original.Select(SnapshotPiece).ToArray();
        }
        if (r.Action=="capture_assembly")
        {
            string name=CombatRules.BlueprintName(r.Name);
            if (!ship.CreatorDetails.IsMine || r.Requester!=null || r.RequestHost)
                return Reply.Fail("Capture the local player's own ship directly in Designer.");
            var offsets=pieces.Select(p=>p.At(AssemblyPlan.Translate(p.Cell,origin,new int[3]))).ToArray();
            if (r.ConfirmSave) AssemblyLibrary.Save(root,name,offsets);
            return Data(r.ConfirmSave ? "Local assembly saved. The live ship and presets are untouched." :
                "Read-only capture preview. Set confirmSave=true only after approval of this name and selection.",
                new {Name=name,Saved=r.ConfirmSave,Grid=gridId,Count=pieces.Length,Parts=offsets});
        }

        var remove=r.Action is "move_assembly" or "replace_assembly";
        var excluded=remove ? new HashSet<Block>(original) : new HashSet<Block>();
        var old=remove ? RemovalSteps(grid,pieces,original,excluded) : Array.Empty<EditOp>();

        AssemblyPiece[] incoming;
        if (r.Action=="mirror_edit")
        {
            if (mirrorOps)
            {
                if (r.Min!=null || r.Max!=null || r.Operations!.Length is <1 or >AssemblyPlan.Limit)
                    return Reply.Fail("Choose a live box or 1–80 independent placement operations.");
                pieces=r.Operations.Select(op=>InputPiece(op,grid)).ToArray();
            }
            incoming=pieces.Select(p=>Reflected(p,r.Member)).ToArray();
            if (mirrorOps)
            {
                var sourceCells=new HashSet<Vector3i>(pieces.SelectMany(p=>NativeEditor.Footprint(
                    Resolve(p.Item.ToString()),AssemblyCell(p.Cell),p.Rotation)));
                if (incoming.Any(p=>NativeEditor.Footprint(Resolve(p.Item.ToString()),AssemblyCell(p.Cell),p.Rotation).Any(sourceCells.Contains)))
                    return Reply.Fail("Mirrored cells would overlap the input. Select one side of the plane.");
            }
        }
        else
        {
            var destination=VesselPlans.Cell(r.Cell);
            if (r.Action=="move_assembly")
            {
                if (origin.SequenceEqual(destination)) return Reply.Fail("The selected box is already there.");
                incoming=pieces.Select(p=>p.At(AssemblyPlan.Translate(p.Cell,origin,destination))).ToArray();
            }
            else if (r.Action=="replace_assembly" && r.Query!=null)
            {
                if (r.Name!=null) return Reply.Fail("Choose either one block or one named assembly.");
                incoming=new[]{new AssemblyPiece {Item=Resolve(r.Query).ComponentId.Guid,Cell=destination,
                    Rotation=r.Member,Color=pieces[0].Color,Settings=r.Config??new Dictionary<string,string>()}};
            }
            else if (r.Action is "replace_assembly" or "stamp_assembly")
            {
                if (r.Config!=null || r.Member!=0) return Reply.Fail("A saved assembly uses its captured rotations and configuration.");
                incoming=AssemblyLibrary.Load(root,CombatRules.BlueprintName(r.Name)).Select(p=>
                    p.At(AssemblyPlan.Translate(p.Cell,new int[3],destination))).ToArray();
            }
            else return Reply.Fail("Unknown assembly tool.");
        }

        var ordered=OrderAssembly(grid,incoming,excluded,false,out bool overlap);
        if (overlap && !r.Override)
            return Reply.Fail("New and existing footprints overlap. Prefer a clear destination, or explicitly set allowClearFirst=true for a removal-first plan that can leave a gap.");
        var steps=AssemblyPlan.Steps(gridId,ordered,old,overlap);
        // Reuse the captured scale during placement, before the dependent full
        // configuration restores response modes and other assembly properties.
        for (int i=1;i<steps.Length;i++)
        {
            if (steps[i].Action!="configure" || steps[i-1].Action!="place" ||
                steps[i].Settings is not {} settings || !settings.TryGetValue("powerScale",out var scale) ||
                !NativeEditor.CanPlaceDrive(Resolve(steps[i-1].Block!).Code?.ClassName??"")) continue;
            if (float.TryParse(scale,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,
                out var power) && power>=0) steps[i-1].Settings=new() { ["powerScale"]=scale };
        }
        string mode=overlap ? "Removal first. Failure can leave a gap. Save a copy before applying." :
            remove ? "Source removal depends on verification of every destination block and setting." : "Copy into empty space.";
        return Data(mode+" Review Suggested with preview_edit. Deferred checks may fail. Verify the final receipt and system links. Run commission_ship after placement to assess the new installation.",
            new { Grid=gridId, SourceCount=old.Length, PlacementCount=ordered.Length,
                ExistingVehicle=StartupReport(ship),ProjectedDrive=steps.Length<=ForecastLimit?Forecast(ship,new Request { Operations=steps }):null,
                ConfigurationCount=ordered.Count(p=>p.Settings.Count>0), ClearsFirst=overlap, Atomic=false,
                Recheck=new[]{"support","connections","power","clearance","limits"} },ops:steps);
    }
}
