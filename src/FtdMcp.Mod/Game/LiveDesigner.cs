using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class Designer : IEngineeringReview, IRemovalPlanner, IIndependentEditPort
{
    private readonly NativeEditor editor=new();
    private readonly VesselInspector vessels=new();
    private readonly Authority authority=new();
    private LiveEdits? live;
    private ProposalChannel? channel;
    public LiveEdits Live => live ??= new LiveEdits(this,
        new ReceiptStore(Path.Combine(Path.GetDirectoryName(Wire.Endpoint)!,"receipts")));
    public string? LiveLabel { get; private set; }
    private float updateLabel;

    EditOp[] IRemovalPlanner.SelectRemovals(string ship,RemovalSelection selection)
    {
        return vessels.PlanSelection(Resolve(ship),ship,directory.ActiveBrief(ship),selection);
    }

    void IEngineeringReview.Review(string id,EditOp[] operations,Reply reply)
    {
        reply.ActiveBrief=directory.ActiveBrief(id);
        reply.EngineeringWarnings=VesselInspector.ReviewEngineering(Resolve(id),operations,reply.ActiveBrief);
    }

    public Reply? Route(Request request)
    {
        if (!yard.Active) return request.RequestHost ? Reply.Fail("Open multiplayer Designer first.") : null;
        return (channel??=new ProposalChannel(directory,Live)).Route(request);
    }
    public void Describe(Reply reply) => channel?.Describe(reply);

    private MainConstruct Resolve(string ship)
    {
        if (!yard.Active) throw new ArgumentException("Open Designer to inspect or edit a live ship.");
        return directory.Resolve(ship);
    }

    string ILivePort.Actor
    {
        get
        {
            var actor=yard.Active ? authority.Actor : "";
            vessels.BindSelections(actor);
            return actor;
        }
    }
    string ILivePort.Name(string id) => Resolve(id).GetBlueprintName();
    string? ILivePort.Denied(string id) => Authority.DeniedForShip(Resolve(id));
    Reply ILivePort.Read(Request request)
    {
        if (request.Action=="search_blocks" || (request.Action=="describe_block" && request.ShipId==null))
            return vessels.Read(null,request);
        var ship=Resolve(request.ShipId!);
        if (request.Action=="save_blueprint") return directory.Save(ship,request.Name!,request);
        if (request.Action=="design_brief") return directory.Brief(ship,request);
        request.Brief=directory.ActiveBrief(request.ShipId!);
        if (request.Action=="commission_ship" && request.Query==null && directory.DrivePolicies.TryGetValue(request.ShipId!,out var policy))
            request.Query=policy.Plan.Profile;
        return vessels.Read(ship,request);
    }

    EditStep ILivePort.Check(string id,EditOp op,string key,ShipRequirements? limits)
    {
        var main=Resolve(id);
        var brief=directory.ActiveBrief(id);
        var step=editor.Check(main,op,key,brief?.MinimumPowerReservePercent??0);
        if (step.Status is not ("ready" or "waiting_materials")) return step;
        var restriction=Authority.BriefConflict(main,brief,op,step.Cells) ??
            Authority.ConstraintDenied(main,limits,op,step.Cells);
        if (restriction!=null)
        {
            step.Status="invalid";
            step.Message=restriction;
            return step;
        }
        if (step.Cost>0 && editor.ResolveGrid(main,op,key) is AllConstruct grid &&
            Authority.Available(main,op,grid) is double available)
        {
            step.AvailableMaterials=available;
            if (available<step.Cost)
            {
                step.Status="waiting_materials";
                step.Message=$"Short {step.Cost-available:0.##} materials.";
            }
            else if (available-step.Cost<step.Cost*.25)
                step.Message+=" Low supply after this placement.";
        }
        return step;
    }

    bool IIndependentEditPort.CanBatch(EditOp op,EditStep check) => NativeEditor.CanBatch(op,check);

    EditStep ILivePort.Submit(string id,EditOp op,string key)
    {
        var ship=Resolve(id);
        return vessels.AfterCommand(ship,editor.Submit(ship,op,key,directory.ActiveBrief(id)?.MinimumPowerReservePercent??0));
    }
    EditStep ILivePort.Verify(string id,EditOp op,string key) => editor.Verify(Resolve(id),op,key);
    void IEngineeringReview.RecordChange(string id,EditOp op) => vessels.NoteChange(id,op);
    EditStep ILivePort.Undo(string id,EditOp op,string key)
    {
        var ship=Resolve(id);
        return vessels.AfterCommand(ship,editor.Undo(ship,op,key,directory.ActiveBrief(id)));
    }

    private void TickLive()
    {
        try
        {
            if (BrilliantSkies.Ftd.Planets.Instances.InstanceSpecification.i.Header.IsMultiplayerMap)
                (channel??=new ProposalChannel(directory,Live)).Tick();
            if (live==null) return;
            live.Tick();
            vessels.Tick();
            if (Time.unscaledTime<updateLabel) return;
            updateLabel=Time.unscaledTime+.25f;
            var state=new Reply();
            live.Describe(state);
            LiveLabel=state.Offer?.Description;
        }
        catch (Exception ex)
        {
            LiveLabel="Live editing paused. "+ex.Message;
            live?.Reset();
        }
    }

    private void DrawLive()
    {
        if (live==null) return;
        // Each footprint follows its own ship or moving child grid, independent of the cursor.
        var remaining=256;
        string? previous=null;
        MainConstruct? main=null;
        foreach (var entry in live.Ghosts())
        {
            if (remaining<=0) break;
            if (entry.step.Status is not ("ready" or "waiting_materials")) continue;
            if (entry.ship!=previous)
            {
                try { main=Resolve(entry.ship); }
                catch (ArgumentException) { main=null; }
                previous=entry.ship;
            }
            if (main==null || editor.ResolveGrid(main,entry.op,entry.key) is not AllConstruct grid) continue;
            var frame=grid.myTransform.localToWorldMatrix;
            foreach (var cell in entry.step.Cells)
            {
                if (remaining--<=0) break;
                ghost.Cell(frame,cell);
            }
        }
    }

    private void ResetLive()
    {
        channel?.Reset();
        channel=null;
        live?.Reset();
        editor.Reset();
        authority.Reset();
        vessels.Reset();
        LiveLabel=null;
    }
}
