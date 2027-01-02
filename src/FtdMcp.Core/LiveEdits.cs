using System.Diagnostics;
using System.Security.Cryptography;

namespace FtdMcp.Core;

// Game access is deliberately synchronous and confined to the simulation thread.
public interface ILivePort
{
    string Actor { get; }
    string Name(string ship);
    string? Denied(string ship);
    Reply Read(Request request);
    EditStep Check(string ship, EditOp op, string key, ShipRequirements? requirements);
    EditStep Submit(string ship, EditOp op, string key);
    EditStep Verify(string ship, EditOp op, string key);
    EditStep Undo(string ship, EditOp op, string key);
}
public interface ILiveDesigner
{
    LiveEdits Live { get; }
    Reply? Route(Request request);
    void Describe(Reply reply);
}

public interface IEngineeringReview
{
    void Review(string ship,EditOp[] operations,Reply reply);
    void RecordChange(string ship,EditOp op);
}

public sealed class EditOffer
{
    public string OperationId { get; set; } = "";
    public string PreviewId { get; set; } = "";
    public string ShipId { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed partial class Reply
{
    public EditOffer? Offer { get; set; }
    public string[]? PendingEdits { get; set; }
}

public sealed partial class LiveEdits(ILivePort port, ReceiptStore journal, Func<int>? clock=null)
{
    public const int Protocol = 7;
    public static bool IsEngineering(string action) => action is "region_map" or
        "inspect_selection" or "refine_selection" or "release_selection" or
        "configure_vehicle" or "fit_propulsion" or "inspect_geometry" or "fair_hull" or "describe_block" or
        "move_assembly" or "mirror_edit" or "replace_assembly" or "capture_assembly" or "list_assemblies" or "stamp_assembly" or
        "inspect_damage" or "assess_repair" or "restore_design" or "watch_ship" or "commission_ship" or "design_brief";
    private sealed class Batch
    {
        public EditReceipt Receipt = new();
        public string PreviewId = Guid.NewGuid().ToString("N");
        public string PreviewHash = "";
        public Reply? PreviewReview;
        public string ApplyHash = "";
        public EditOp[] Ops = Array.Empty<EditOp>();
        public int[] Order = Array.Empty<int>();
        public Dictionary<string,int> Index = new();
        public ShipRequirements? Requirements;
        public double? Budget;
        public bool Approved, Immediate, Cancelled, CancellationDirty, Sleeping, Selection;
        public string? Requester;
        public long Next, Submitted, MaterialRetryAt;
        public TimingWindow? Timing;
        public int Checked,PreviewTouched;
        public int ScanAt;
        public int GroupLimit; // Smaller retry after a refused group. Zero uses the scheduler's target.
        public bool BudgetYielded;
        public EditStep[]? Checkpoint;
        public double Estimate;
        public readonly List<int> Pending=new();
        public readonly HashSet<int> Attempted=new();
        public string[]? OriginalKeys;
        public List<int>?[]? UndoDependents;
        public readonly HashSet<string> ReversedKeys=new();
        public AdaptivePlan? Policy;
        public long Allocation,LastUse;
        public List<string> Chunks=new();
        public bool Activated;
        public string Ship => Receipt.ShipId;
        public string Id => Receipt.OperationId;
        public string StepId(int index) => OriginalKeys?[index] ?? (Receipt.OriginalId ?? Id) + "/" + Ops[index].Key;
    }
    private readonly Dictionary<string,Batch> drafts = new();
    private readonly Dictionary<string,Batch> jobs = new();
    private readonly Queue<Batch> queue = new();
    private readonly HashSet<string> grants = new();
    private string actor = "";
    public static bool IsLive(string action) => IsEngineering(action) || action is "edit_status" or "search_blocks" or "inspect_region" or "find_mounts" or
        "list_resources" or "inspect_systems" or "preview_edit" or "apply_edit" or "verify_edit" or "undo_edit" or "cancel_edit" or
        "inspect_missiles" or "inspect_aps" or "inspect_ai" or "check_weapons" or "combat_telemetry" or "save_blueprint";

    public IEnumerable<(string ship, EditOp op, string key, EditStep step)> Ghosts()
    {
        foreach (var b in drafts.Values)
            for (int i=0; i<b.Ops.Length; i++)
                yield return (b.Ship,b.Ops[i],b.StepId(i),b.Receipt.Steps[i]);
    }

    public void Reset()
    {
        // Lost session identity invalidates every unsubmitted instruction. An in-flight
        // native command may still land, so its final disposition stays unknown.
        while (queue.Count != 0)
        {
            var b = queue.Dequeue();
            foreach (var s in b.Receipt.Steps)
                if (Unsent(s)) Set(s,"cancelled","Session ended.");
                else if (s.Status is "pending" or "submitted") Set(s,"unknown","Session ended during submission.");
            try { Persist(b); } catch (Exception) { /* The durable reservation already prevents replay. */ }
        }
        (port as IAdaptivePort)?.AdaptiveEnd(null);
        uploads.Clear();
        journal.Flush();
        drafts.Clear();
        grants.Clear();
        // Actor changes can reset this session without resetting the native editor.
        foreach (var job in jobs.Values.ToArray()) Release(job);
        actor = "";
    }

    private void SyncActor()
    {
        string current = port.Actor;
        if (actor != current) { Reset(); actor = current; }
    }

    public void Describe(Reply reply, string? ship = null)
    {
        SyncActor();
        if (drafts.Count+queue.Count+uploads.Count>0)
            reply.PendingEdits=drafts.Values.Concat(queue).Where(b=>ship==null || ship==b.Ship).Select(b=>b.Id)
                .Concat(uploads.Where(p=>ship==null || ship==p.Value.Ship).Select(p=>p.Key)).Take(128).ToArray();
        if (ship != null && grants.Contains(ship)) reply.ApprovedShipId = ship;
        if (ship!=null && port is IAdaptivePort tuning) tuning.DescribeTuning(ship,reply);
        if (ship == null && grants.Count == 1) reply.ApprovedShipId = grants.Single();
        if (Offered(ship) is not Batch b || OfferSummary(b) is not string summary) return;
        reply.Offer = new EditOffer { OperationId=b.Id, PreviewId=b.PreviewId, ShipId=b.Ship,
            Description=summary +
                (b.Requester==null ? "Approve this ship for this session." : "Approve only this proposal as host.") };
    }

    private static string Id(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id!.Length > 128 || id.Any(char.IsControl))
            throw new ArgumentException("Supply a stable operation ID of 1 to 128 characters.");
        return id;
    }

    private static string Fingerprint(Request r)
    {
        // Transport IDs, retry time and camera state are not part of an edit.
        var canonical = new Request { Id="", Action=r.Action, Operations=r.Operations, ShipId=r.ShipId,
            PreviewId=r.PreviewId, OriginalId=r.OriginalId, EditApproved=r.EditApproved,
            PreviewOnly=r.PreviewOnly,
            ConfirmSession=r.ConfirmSession, Budget=r.Budget, Requirements=r.Requirements, Remove=r.Remove,Replace=r.Replace,
            OriginalIds=r.OriginalIds,StepKeys=r.StepKeys,TuningOnly=r.TuningOnly,AdaptivePlan=r.AdaptivePlan };
        using var buffer = new MemoryStream();
        Wire.Write(buffer,canonical);
        using var hash = SHA256.Create();
        buffer.Position=0;
        return Convert.ToBase64String(hash.ComputeHash(buffer));
    }

    private static EditStep Set(EditStep s, string status, string why)
    {
        s.Status=status; s.Message=why;
        return s;
    }
    private static bool Unsent(EditStep s) => s.Status is "queued" or "waiting_materials";
    private static bool Waiting(EditStep s) => s.Status is "pending" or "submitted" || Unsent(s);
    private static void StopUnsent(Batch b)
    {
        if (b.Cancelled) return;
        b.Cancelled=true;
        // An agent can poll before the next frame. Keep submitted work pending,
        // and publish one checkpoint on the next tick even if verification stalls.
        foreach (var s in b.Receipt.Steps.Where(Unsent))
        {
            Set(s,"cancelled","Session approval revoked or edit cancelled.");
            b.CancellationDirty=true;
        }
        UpdateStatus(b);
    }
    private static EditStep WithKey(EditStep step, EditOp op)
    {
        step.Key=op.Key;
        step.Action=op.Action;
        step.Grid=op.Grid??"main";
        step.Block=op.Block;
        step.Cell=op.Cell;
        step.Rotation=step.Rotation??op.Rotation;
        step.Facing=op.Rotation==null && op.Action is not ("configure" or "remove") ? op.Orientation??(op.AttachTo!=null?"connector":op.Facing) : null;
        step.FootprintSize=step.Cells.Length;
        return step;
    }
    private static bool ValidCost(double n) => n >= 0 && !double.IsInfinity(n);
    private static bool ExceptionStatus(string status) => status is not
        ("verified" or "reversed" or "queued" or "pending" or "submitted" or "ready" or "checking");

    // Guest reports already contain all (at most 16) permitted rows. Apply the
    // same summary and count rules locally without altering the cached host report.
    public static EditReceipt GuestPage(EditReceipt receipt,bool summary,int offset) =>
        Snapshot(receipt,summary,offset,16);

    private static EditReceipt Snapshot(EditReceipt receipt,bool summary=false,int offset=0,int take=int.MaxValue,
        EditStep[]? previous=null)
    {
        // Bridge workers serialize after the frame ends. Never hand out mutable scheduler state.
        var selected=summary ? receipt.Steps.Where(s=>ExceptionStatus(s.Status)) : receipt.Steps;
        // Only private checkpoints share unchanged immutable rows. Tool responses
        // and live verification always get fresh, detached steps.
        var steps=selected.Skip(offset).Take(take).Select((s,i)=>
            previous!=null && s.SameProgress(previous[i]) ? previous[i] :
            new EditStep { Key=s.Key, Status=s.Status, Message=s.Message,
            Group=s.Group, Recovery=s.Recovery, Sequence=s.Sequence,ReportCursor=s.ReportCursor,
            Action=s.Action, Block=s.Block, Cell=s.Cell?.ToArray(), Rotation=s.Rotation, Facing=s.Facing,
            Grid=s.Grid, FootprintSize=s.FootprintSize, Cost=s.Cost, Charged=s.Charged, AvailableMaterials=s.AvailableMaterials,
            Reversible=s.Reversible, Revision=s.Revision }).ToArray();
        return new EditReceipt { OperationId=receipt.OperationId,
            OriginalId=receipt.OriginalId, ShipId=receipt.ShipId, Actor=receipt.Actor, Requester=receipt.Requester,
            Total=receipt.Steps.Length,Recoveries=receipt.Steps.Count(s=>s.Recovery!=null),Offset=offset,
            Counts=receipt.Steps.GroupBy(s=>s.Status).ToDictionary(g=>g.Key,g=>g.Count()),Status=receipt.Status, Steps=steps };
    }

    private static Reply Result(EditReceipt receipt,string? preview=null,bool summary=false,int offset=0,int limit=int.MaxValue,
        Request? request=null,EditOp[]? suggested=null)
    {
        if (request?.Detail!=null) return Present(receipt,request,preview,limit,suggested);
        int size=Math.Min(limit,receipt.Steps.Length>256 ? LiveOptions.Current.PageSize : 256);
        var snapshot=Snapshot(receipt,summary,offset,size);
        var r=new Reply { Ok=true,PreviewId=preview,Receipt=snapshot,Message=receipt.Status+" | "+
            string.Join(", ",snapshot.Counts!.Select(g=>g.Value+" "+g.Key))+
            (summary ? ". Exceptions only. Set summary=false for detailed results." : "") };
        if (snapshot.Recoveries!=0) r.Message+=$" {snapshot.Recoveries} recovery event(s). See edit_status.";
        int count=summary ? snapshot.Counts!.Where(p=>ExceptionStatus(p.Key)).Sum(p=>p.Value) : snapshot.Total;
        if (snapshot.Steps.Length==size && offset+size<count) r.NextOffset=offset+size;
        return r;
    }

    public Reply Execute(Request r)
    {
        try
        {
            if (r.ViewRevision!=null && (r.Detail!="exceptions" ||
                !(r.Action is "verify_edit" or "inspect_selection" || r.Action=="undo_edit" && r.PreviewOnly)))
                return Reply.Fail("Use viewRevision only for exception pages of a retained result or undo estimate.");
            if (!ResultView.Supported(r.Detail)) return Reply.Fail("Use auto, summary, full or exceptions.");
            if (r.Protocol != Protocol) return Reply.Fail("This edit requires the 0.8 MCP and mod together.");
            if (r.AdaptivePlan!=null && (r.Action!="preview_edit" || r.RequestHost || r.Requester!=null))
                return Reply.Fail("Adaptive rules require a local reviewed preview.");
            if ((r.Remove!=null || r.Replace!=null) && (r.Action!="preview_edit" || r.Operations!=null ||
                r.Remove!=null && r.Replace!=null || r.RequestHost || r.Requester!=null))
                return Reply.Fail("Choose one selector for a local preview. Guests must propose explicit operations.");
            SyncActor();
            ExpirePreviews(onRequest:true);
            stagedHashes=null;
            if (r.Part!=null || r.Parts!=null)
            {
                var page=Stage(r);
                if (page!=null)
                {
                    page.Protocol=Protocol;
                    if (page.PreviewId!=null) Describe(page,r.ShipId);
                    return page;
                }
            }
            if (r.OperationId!=null && uploads.ContainsKey(r.OperationId) && r.Action is not ("cancel_edit" or "verify_edit"))
                return Reply.Fail("Plan upload incomplete. Send the remaining parts or cancel it.");
            bool retry=r.Action=="apply_edit" && r.OperationId!=null && jobs.ContainsKey(r.OperationId);
            var reply = Dispatch(r);
            if (reply.Receipt is { } receipt && jobs.TryGetValue(receipt.OperationId,out var measured))
            {
                reply.Timing=measured.Timing?.Read(port);
                if (reply.Display!=null) reply.Display.Budget=measured.Budget;
            }
            if (reply.Ok && !retry && r.Action=="apply_edit" && r.OperationId!=null &&
                jobs.TryGetValue(r.OperationId,out var batch))
                Review(batch,reply);
            if (reply.Ok && r.Action=="design_brief" && r.Plan is "set" or "clear" or "load" or "copy")
                foreach (var draft in drafts.Values.Where(d=>d.Ship==r.ShipId)) draft.PreviewReview=null;
            reply.Protocol=Protocol;
            // MCP verify_edit takes only an operation ID. Scope the approval, offer and
            // tuning information to its ship even when a different copy is selected.
            Describe(reply,r.Action=="verify_edit" && !string.IsNullOrEmpty(reply.Receipt?.ShipId)
                ? reply.Receipt!.ShipId : r.ShipId);
            return reply;
        }
        catch (Exception ex) { return Reply.Fail(ex.Message); }
    }

    // Forecast the same dependency and priority order used by dispatch. A reviewed apply
    // has only IDs on the wire, so both paths use the scheduler's frozen operations.
    private void Review(Batch batch,Reply reply)
    {
        var planned=batch.Order.Where(i=>batch.Receipt.Steps[i].Status!="skipped").Select(i=>batch.Ops[i]).ToArray();
        if (planned.Length==0) return;
        if (reply.PreviewId!=null && planned.Any(o=>o.Action is "place" or "rotate" or "replace" or "remove"))
        {
            try
            {
                var check=port.Read(new Request { Action="check_weapons", ShipId=batch.Ship, Operations=planned, Plan="preview" });
                if (check.Ok)
                {
                    reply.DataJson=check.DataJson;
                    // Keep the finding count and provisional status even when rows are omitted.
                    if (check.DataJson!=null) reply.Message+=" "+check.Message;
                }
                else reply.Message+=" Weapon check unavailable. "+check.Message;
            }
            catch (Exception e) { reply.Message+=" Weapon check unavailable. "+e.Message; }
        }
        if (port is IEngineeringReview review)
        {
            try { review.Review(batch.Ship,planned,reply); }
            catch (Exception e) { reply.EngineeringWarnings=new[]{"Engineering forecast unavailable. "+e.Message}; }
        }
    }

    private Reply Dispatch(Request r)
    {
        if (r.Action=="edit_status") return Status(r);
        if (r.Action=="undo_edit" && (r.Offset<0 || r.Offset!=0 && !r.PreviewOnly))
            return Reply.Fail("Use a nonnegative offset only with previewOnly=true. Execute the reviewed undo at offset 0.");
        if (r.Action=="verify_edit")
        {
            string id=Id(r.OperationId);
            if (r.Offset<0) return Reply.Fail("Use a nonnegative offset.");
            if (uploads.TryGetValue(id,out var upload))
            {
                var progress=AcknowledgePart(id,upload.Ship,upload.Chunks.Count,upload.Count);
                progress.Message+=" No preview yet. Resume the same upload or cancel with shipId and operationId.";
                return progress;
            }
            if (jobs.TryGetValue(id,out var active))
            {
                active.LastUse=Stamp();
                if (r.Summary) return Result(active.Receipt,summary:true,offset:r.Offset);
                // A readback page advances by exactly the number of returned roots. Otherwise
                // the default 24-row page and 16 live checks overlap eight rows per poll.
                bool readback=active.Receipt.Status is not ("pending" or "waiting_materials");
                var reply=Result(active.Receipt,offset:r.Offset,limit:readback?16:int.MaxValue,request:r);
                if (!reply.Ok || reply.Display?.DetailUsed is "summary" or "exceptions") return reply;
                var steps=reply.Receipt!.Steps;
                if (readback && r.Offset<active.Ops.Length)
                {
                    int end=r.Offset+steps.Length;
                    for (int i=r.Offset;i<end;i++)
                    {
                        var step=steps[i-r.Offset];
                        if (step.Status is not ("verified" or "reversed" or "partial" or "unknown")) continue;
                        try
                        {
                            if (reply.Display!=null) reply.Display.LiveReadback=true;
                            var current=port.Verify(active.Ship,active.Ops[i],active.StepId(i));
                            step.CurrentStatus=current.Status;
                            step.CurrentMessage=current.Message;
                        }
                        catch (Exception e) { step.CurrentStatus="unknown"; step.CurrentMessage=e.Message; }
                    }
                    // Current observations belong to this page only. Leave durable counts intact.
                    if (steps.Any(s=>s.CurrentStatus!=null &&
                        (s.CurrentStatus!=s.Status || s.CurrentStatus is not ("verified" or "reversed"))))
                        reply.Message=reply.Message.TrimEnd('.')+". Live readback differs or is incomplete. Inspect CurrentStatus and reconcile before proceeding. Do not replay.";
                }
                return reply;
            }
            if (drafts.TryGetValue(id,out var draft))
            {
                var view=PreviewSummary(draft,r.Offset,r.Summary,r);
                if (r.Summary || !view.Ok || view.Display?.DetailUsed is "summary" or "exceptions") return view;
                // A page of complex settings may exceed the bridge limit even when the
                // original upload was chunked. Keep the draft and receipt page aligned.
                int take=0;
                long bytes=0;
                foreach (var op in draft.Ops.Skip(r.Offset).Take(view.Receipt!.Steps.Length))
                {
                    bytes+=CostOf(op)-BaseBytes+2048;
                    if (take>0 && bytes>720000) break;
                    take++;
                }
                if (take<view.Receipt.Steps.Length)
                {
                    view.Receipt.Steps=view.Receipt.Steps.Take(take).ToArray();
                    view.NextOffset=r.Offset+take;
                    if (view.Display!=null) view.Display.Returned=take;
                }
                view.Suggested=CopyOperations(draft.Ops.Skip(r.Offset).Take(take).ToArray());
                return view;
            }
            var prior=journal.Find(id);
            return prior==null ? Reply.Fail("Unknown operation ID or expired preview. Inspect the ship before issuing new work.") : Result(prior,summary:r.Summary,offset:r.Offset,request:r);
        }
        if (r.Action=="search_blocks" || (r.Action=="describe_block" && r.ShipId==null)) return port.Read(r);
        if (string.IsNullOrWhiteSpace(r.ShipId)) return Reply.Fail("Supply the live shipId from list_ships.");
        var ship=r.ShipId!;
        if (r.Action=="cancel_edit")
        {
            if (r.Revoke)
            {
                (port as IAdaptivePort)?.AdaptiveEnd(ship);
                foreach (var entry in uploads.Where(p=>p.Value.Ship==ship).ToArray()) uploads.Remove(entry.Key);
                grants.Remove(ship);
                foreach (var workItem in queue.Where(x=>x.Ship==ship)) StopUnsent(workItem);
                foreach (var item in drafts.Values.Where(x=>x.Ship==ship).ToArray()) drafts.Remove(item.Id);
                return Reply.Success("Approval revoked. Submitted changes still go through verification.");
            }
            var id=Id(r.OperationId);
            if (uploads.TryGetValue(id,out var upload) && upload.Ship==ship && r.PreviewId==null)
            {
                uploads.Remove(id);
                return Reply.Success("Unapproved plan parts discarded.");
            }
            if (drafts.TryGetValue(id,out var candidate) && candidate.Ship==ship && candidate.PreviewId==r.PreviewId)
            {
                drafts.Remove(id);
                return Reply.Success("Edit preview cancelled.");
            }
            if (!jobs.TryGetValue(id,out var work) || work.Ship!=ship || r.PreviewId!=null)
                return Reply.Fail("No matching preview or queued edit.");
            if (!queue.Contains(work))
            {
                var settled=r.Detail==null?Reply.Success(""):Result(work.Receipt,request:r);
                settled.Message="Operation already settled. No changes cancelled. "+settled.Message;
                return settled;
            }
            if (work.Policy!=null) (port as IAdaptivePort)?.AdaptiveEnd(ship);
            StopUnsent(work);
            var stopped=Result(work.Receipt,summary:true,request:r);
            stopped.Message="Stopped unsubmitted work. "+stopped.Message;
            return stopped;
        }

        if (r.Action=="capture_assembly" && r.ConfirmSave || r.Action=="restore_design" && r.Plan=="capture" ||
            r.Action=="design_brief" && r.Plan is "set" or "clear" or "load" or "copy")
        {
            if (r.RequestHost || r.Requester!=null) return Reply.Fail("Local design management only.");
            if (queue.Any(b=>b.Ship==ship)) return Reply.Fail("Wait for submitted changes to settle before capturing or changing the brief.");
        }
        if (IsEngineering(r.Action) || r.Action is "inspect_region" or "inspect_systems" or "list_resources" or "find_mounts" or
            "inspect_missiles" or "inspect_aps" or "inspect_ai" or "check_weapons" or "combat_telemetry") return port.Read(r);
        if (r.Action=="save_blueprint")
        {
            if (!r.ConfirmSave || r.RequestHost || r.Requester!=null)
                return Reply.Fail("Confirm this local save with confirmSave=true.");
            if (port.Denied(ship) is string reason) return Reply.Fail(reason);
            if (queue.Any(b=>b.Ship==ship)) return Reply.Fail("Wait for queued edits before saving.");
            if (r.Name!=null) r.Name=CombatRules.BlueprintName(r.Name);
            return port.Read(r);
        }
        if (r.Action=="preview_edit" && r.OperationId==null) r.OperationId=Guid.NewGuid().ToString("N");
        var opId=Id(r.OperationId);
        var hash=Fingerprint(r);
        if (jobs.TryGetValue(opId,out var existing))
            return existing.ApplyHash==hash ? Result(existing.Receipt,request:r) : Reply.Fail("Operation ID already claimed by a different request.");
        if (r.Action=="preview_edit")
        {
            r.AdaptivePlan?.Validate();
            if (r.AdaptivePlan!=null && port is not IAdaptivePort) return Reply.Fail("Adaptive tuning requires a matching live mod.");
            if (drafts.TryGetValue(opId,out var old))
                return old.PreviewHash==hash ? PreviewSummary(old,request:r) : Reply.Fail("Use a new operation ID for a changed preview.");
            if (journal.Find(opId)!=null) return Reply.Fail("Operation already submitted. Use verify_edit.");
            if ((r.Remove??r.Replace) is RemovalSelection selection)
            {
                if (port is not IRemovalPlanner planner) return Reply.Fail("Removal selections require a matching live Designer mod.");
                selection.Validate();
                if (r.Replace!=null && (string.IsNullOrWhiteSpace(r.Replace.WithBlock) || r.Replace.WithBlock.Length>180))
                    return Reply.Fail("Use withBlock with an exact installed replacement name or GUID.");
                var selected=planner.SelectRemovals(ship,selection);
                if (selected.Any(o=>o.Action!="remove" || string.IsNullOrEmpty(o.ExpectedBlock)))
                    return Reply.Fail("Removal selection contains an unguarded step. Inspect the region again.");
                if (r.Replace!=null)
                    foreach (var op in selected)
                    {
                        if (op.Rotation==null) return Reply.Fail("Source rotation unavailable. Reinspect or supply explicit operations.");
                        op.Action="replace";
                        op.Block=r.Replace.WithBlock;
                        op.Key="replace-"+op.Priority;
                    }
                return Preview(Plan(r,hash,selected),r);
            }
            return Preview(Plan(r,hash),r);
        }
        if (r.Action is not ("apply_edit" or "undo_edit")) return Reply.Fail("Invalid live request.");
        if (journal.Find(opId)!=null)
        {
            if (!journal.TryBegin(opId,hash,out var prior) && prior!=null) return Result(prior,request:r);
            return Reply.Fail("Reservation could not be reconciled. Use verify_edit.");
        }
        if (string.IsNullOrEmpty(actor)) return Reply.Fail("No active player.");
        if (port.Denied(ship) is string denied) return Reply.Fail(denied);

        Batch b;
        bool reviewed=r.PreviewId!=null;
        if (r.Action=="undo_edit")
        {
            if (!grants.Contains(ship)) return Reply.Fail("Ship approval is no longer active.");
            b=PrepareUndo(r,opId,ship);
            if (r.PreviewOnly)
            {
                b.Receipt.Status="preview";
                var view=Result(b.Receipt,offset:r.Offset,request:r);
                if (!view.Ok) return view;
                if (view.Display!=null)
                {
                    view.Display.Eligible=b.Receipt.Steps.Count(s=>s.Status=="queued");
                    view.Display.Blocked=b.Receipt.Steps.Length-view.Display.Eligible;
                    view.Display.RequiresEditApproval=b.Receipt.Steps.Any(s=>s.Status=="queued" && s.Action is not ("place" or "prefab"));
                }
                view.Message+=". Eligibility estimate only. Page with undo_edit, previewOnly=true and NextOffset. To execute, omit previewOnly and offset.";
                return view;
            }
            if (!r.EditApproved && b.Receipt.Steps.Any(s=>s.Status=="queued" && s.Action is not ("place" or "prefab")))
                return Reply.Fail("This undo changes existing work. Supply editApproved=true under ship approval. No steps submitted.");
        }
        else if (reviewed)
        {
            if (r.Operations!=null || r.Budget!=null || r.Requirements!=null ||
                !drafts.TryGetValue(opId,out var draft) || draft.PreviewId!=r.PreviewId || draft.Ship!=ship)
                return Reply.Fail("Use exactly the reviewed ship, operation ID and preview ID. If the preview expired or its inputs changed, preview again.");
            b=draft;
            // A refused apply usually means the player is being asked. Keep the preview for the answer.
            b.PreviewTouched=Now();
            if (b.Receipt.Status!="preview") return Reply.Fail("Preflight still in progress. Review verify_edit before applying.");
            if (!r.EditApproved && RequiresEditApproval(b))
                return Reply.Fail("Changes to existing work or drive settings require editApproved=true under ship approval. The same preview remains available.");
        }
        else
        {
            if (drafts.ContainsKey(opId)) return Reply.Fail("Supply the preview ID to apply a pending edit.");
            b=Plan(r,hash);
            if (!grants.Contains(ship) || !r.EditApproved && RequiresEditApproval(b) ||
                b.Receipt.Steps.Any(s=>!s.Reversible || s.Status is not ("ready" or "waiting_materials")))
                return Preview(b,r);
            b.Immediate=true;
        }
        if (b.Requester!=null && !(reviewed && r.ConfirmSession))
            return Reply.Fail("The host must review and confirm this guest proposal explicitly.");
        if (!grants.Contains(ship) && !(reviewed && r.ConfirmSession))
            return Reply.Fail("Confirm this ship for the session in chat or by F8.");
        if (!journal.TryBegin(opId,hash,out var retry))
            return retry==null ? Reply.Fail("Operation already reserved. Use verify_edit.") : Result(retry,request:r);
        if (b.Requester==null) grants.Add(ship);
        if (b.Receipt.OriginalId!=null || b.Policy!=null) (port as IAdaptivePort)?.AdaptiveEnd(ship);
        b.ApplyHash=hash;
        b.PreviewReview=null;
        b.Approved=r.EditApproved;
        drafts.Remove(opId);
        if (b.Receipt.OriginalId==null)
            foreach (var step in b.Receipt.Steps)
                if (step.Status!="skipped") Set(step,"queued","");
        b.LastUse=Stamp();
        b.Timing=new TimingWindow(port);
        jobs.Add(opId,b);
        b.Receipt.Status="pending";
        queue.Enqueue(b);
        return Result(b.Receipt,request:r);
    }
    private static bool RequiresEditApproval(Batch b)=>b.Policy!=null || b.Ops.Any(o=>
        o.Action is not ("place" or "prefab") || o.Settings?.ContainsKey("powerScale")==true);

    private Reply Preview(Batch b,Request r)
    {
        drafts.Add(b.Id,b);
        return PreviewSummary(b,request:r);
    }

    private Reply PreviewSummary(Batch b,int offset=0,bool summary=false,Request? request=null)
    {
        b.PreviewTouched=Now();
        var result=Result(b.Receipt,b.PreviewId,summary,offset,request:request,suggested:b.Ops);
        if (!result.Ok) return result;
        if (result.Display!=null)
        {
            result.Display.RequiresEditApproval=RequiresEditApproval(b);
            result.Display.Budget=b.Budget;
            result.Display.Cost=b.Estimate;
        }
        if (b.Receipt.Status=="preparing")
        {
            result.Message+=". Preflight is incomplete. Call verify_edit and review the preview before applying.";
            return result;
        }
        result.Message=result.Message.TrimEnd('.');
        if (RequiresEditApproval(b))
            result.Message+=". Changing existing work or configuring drives requires editApproved=true";
        if (b.Selection)
            result.Message+=$". {b.Ops.Length} distinct blocks in outside-in order. Apply this preview once. Each step rechecks the original block and live supports. Changed or unsafe blocks will be skipped.";
        double? available=b.Receipt.Steps.Min(s=>s.AvailableMaterials);
        result.Message+=". Estimated material cost "+b.Estimate.ToString("0.##")+".";
        if (b.Estimate>b.Budget) result.Message+=" Estimated cost exceeds the spending limit. Review the plan and budget before applying.";
        if (available.HasValue && b.Estimate>=available.Value)
            result.Message+=" Shared supplies could be exhausted. Estimated shortfall at the lowest observed balance: "+
                (b.Estimate-available.Value).ToString("0.##")+".";
        result.Message+=b.Requester==null ? (grants.Contains(b.Ship) ? " Ship approval active." : " Confirm this ship for the session before applying.") :
            " Host confirmation is required for this proposal only.";
        // Forecast once after preflight, including for multi-frame or multipart plans.
        // Keep the same review visible on polls without rescanning the whole vehicle.
        if (b.PreviewReview==null)
        {
            var review=new Reply { PreviewId=b.PreviewId };
            Review(b,review);
            b.PreviewReview=review;
        }
        result.Message+=b.PreviewReview.Message;
        result.EngineeringWarnings=b.PreviewReview.EngineeringWarnings?.ToArray();
        result.ActiveBrief=Detach(b.PreviewReview.ActiveBrief);
        if (!summary && offset==0 && b.PreviewReview.DataJson is string data)
        {
            if ((result.Display?.DetailUsed is "summary" or "exceptions") && data.Length>2048)
                result.Message+=" Inspect the weapon forecast with verify_edit detail=full before applying.";
            else result.DataJson=data;
        }
        return result;
    }

    private static EditOp[] CopyOperations(EditOp[] source) =>
        source.Select(o=>o?.Copy() ?? throw new ArgumentException("Missing edit step.")).ToArray();

    private Batch Plan(Request r,string hash,EditOp[]? selected=null)
    {
        var source=selected??r.Operations;
        if (source==null || source.Length==0 || (source.Length>256 && (r.Action!="preview_edit" || r.Requester!=null || r.RequestHost)))
            throw new ArgumentException("Use a local reviewed preview for plans above 256 steps.");
        var allocation=source.Sum(CostOf);
        var retire=Retirements(allocation,source.Length);
        // Isolate the reviewed work from mutable requests and retries, including nested settings.
        var ops=CopyOperations(source);
        if (r.Budget is double limit && !ValidCost(limit)) throw new ArgumentException("Use a finite nonnegative budget.");
        port.Name(r.ShipId!);
        var b=new Batch { PreviewHash=hash, Ops=ops, Selection=selected!=null, Budget=r.Budget, Requirements=r.Requirements?.Copy(), Requester=r.Requester,
            Receipt=new EditReceipt { ShipId=r.ShipId!, OperationId=r.OperationId!, Actor=actor, Requester=r.Requester,
                Status="preview", Steps=new EditStep[ops.Length] } };
        b.Chunks=stagedHashes??new List<string>();
        b.Policy=Detach(r.AdaptivePlan);
        if (b.Policy!=null) ((IAdaptivePort)port).ValidateAdaptive(b.Ship,b.Policy,ops);
        b.Allocation=allocation;
        var steps=b.Receipt.Steps;
        for (int i=0;i<ops.Length;i++)
        {
            var op=ops[i] ?? throw new ArgumentException("A step is missing.");
            if (string.IsNullOrEmpty(op.Key)) op.Key="step-"+(i+1);
            if (op.Key.Length>64 || op.Key.Contains("/") || op.Key.Any(char.IsControl) || b.Index.ContainsKey(op.Key))
                throw new ArgumentException("Use unique step keys up to 64 characters without slashes.");
            b.Index.Add(op.Key,i);
            steps[i]=WithKey(new EditStep { Status="checking" },op);
            if (op.Cell==null || op.Cell.Length!=3 || op.Cell.Any(n=>n is < -4096 or > 4096) ||
                op.Action is not ("place" or "remove" or "replace" or "rotate" or "configure" or "prefab") ||
                op.DependsOn==null || op.DependsOn.Any(string.IsNullOrEmpty) ||
                op.Rotation is <0 or >23 || op.Block?.Length>180 || op.Facing==null || op.Grid?.Length>80 ||
                op.Color is <0 or >31 || op.Color.HasValue && op.Action!="place" || op.ExpectedBlock?.Length>128 ||
                op.Orientation?.Length>32 || op.AttachTo!=null && (op.AttachTo.Length!=3 || op.AttachTo.Any(n=>n is < -4096 or >4096)) ||
                (op.Orientation!=null || op.AttachTo!=null) && (op.Rotation.HasValue || op.Action is not ("place" or "replace" or "rotate")) ||
                op.Settings?.Count>32 || op.Settings?.Any(p=>p.Key.Length>64 || p.Value==null || p.Value.Length>(p.Key=="missileRecipe" ? 4096 : 256))==true)
                Set(steps[i],"skipped","Invalid action, local cell, rotation, settings or dependencies.");
        }

        b.Order=Order(b);
        // Keep the common two-step case synchronous, amortize larger inspections.
        Preflight(b,ops.Length<=8 ? int.MaxValue : LiveOptions.Current.FrameBudgetMs);
        foreach (var old in retire) Release(old);
        return b;
    }

    // Only a predecessor that actually creates or updates this target can substitute
    // for freezing its current identity. NativeEditor checks that predecessor's result.
    private static bool TargetFromDependency(Batch batch,EditOp op)
    {
        foreach (var dep in op.DependsOn)
        {
            if (!batch.Index.TryGetValue(dep,out int index)) continue;
            var source=batch.Ops[index];
            if (op.Grid=="@"+dep && source.Action=="place") return true;
            if ((source.Grid==op.Grid || source.IsMainGrid() && op.IsMainGrid()) &&
                source.Action is "place" or "replace" or "rotate" or "configure" &&
                source.Cell.SequenceEqual(op.Cell)) return true;
        }
        return false;
    }

    private void Preflight(Batch b,int milliseconds)
    {
        var timer=Stopwatch.StartNew();
        var steps=b.Receipt.Steps;
        do
        {
            var i=b.Order[b.Checked++];
            if (steps[i].Status=="skipped") continue;
            var op=b.Ops[i];
            if (op.Action is "replace" or "remove" or "rotate" or "configure" &&
                op.ExpectedBlock==null && port is IIdentityPort identity && !TargetFromDependency(b,op))
            {
                try { op.ExpectedBlock=identity.FreezeBlock(b.Ship,op); }
                catch (Exception e) { Set(steps[i],"skipped",e.Message);continue; }
                if (string.IsNullOrEmpty(op.ExpectedBlock)) { Set(steps[i],"skipped","No original block to bind.");continue; }
            }
            var step=steps[i]=Check(b,i);
            if (step.Status=="invalid" && b.Ops[i].DependsOn.Length!=0)
                Set(step,"deferred","Recheck after dependencies. "+step.Message);
            b.Estimate+=step.Cost;
            if (b.Estimate>b.Budget) step.Message+=" Estimated cumulative cost exceeds the spending limit.";
        }
        while (b.Checked<b.Order.Length && timer.ElapsedMilliseconds<milliseconds);
        b.Receipt.Status=b.Checked==b.Order.Length ? "preview" : "preparing";
        if (b.Receipt.Status=="preview") b.PreviewTouched=Now();
    }

    private static bool Essential(EditOp op)
    {
        var label=(op.Block??"").ToLowerInvariant();
        if (Guid.TryParse(label,out var block)) return Vital.Contains(block);
        return new[]{"engine","fuel","pump","rudder","power","propeller","mainframe","controller","battery"}
            .Any(part=>label.Contains(part));
    }
    private static readonly HashSet<Guid> Vital=new()
    {
        Outfit.Generator,Outfit.Cylinder,Outfit.Fuel,Outfit.Injector,Outfit.Radiator,Outfit.Controller,
        Propulsion.Propeller,Propulsion.Rudder,ShipRequirements.Pump,VesselPlans.Mainframe
    };

    private EditStep Check(Batch b,int i)
    {
        var op=b.Ops[i];
        try
        {
            var s=WithKey(port.Check(b.Ship,op,b.StepId(i),b.Requirements),op);
            if (op.ExpectedRevision!=null && op.ExpectedRevision!=s.Revision)
                Set(s,"invalid","This block no longer matches the requested revision.");
            if (!ValidCost(s.Cost)) { s.Cost=0; Set(s,"invalid","Unreliable cost estimate."); }
            return s;
        }
        catch (Exception ex) { return WithKey(new EditStep { Message=ex.Message },op); }
    }

    private static void UpdateStatus(Batch b)
    {
        var r=b.Receipt;
        r.Status=r.Steps.Any(s=>s.Status is "pending" or "submitted") ? "pending" :
            b.Sleeping && r.Steps.Any(s=>s.Status=="waiting_materials") ? "waiting_materials" :
            r.Steps.Any(s=>s.Status=="queued") ? "pending" :
            r.Steps.Any(s=>s.Status=="waiting_materials") ? "waiting_materials" :
            r.Steps.All(s=>s.Status==r.Steps[0].Status) ? r.Steps[0].Status : "partial";
    }

    private void Persist(Batch b)
    {
        UpdateStatus(b);
        var r=b.Receipt;
        // Don't persist transient preview meshes with every receipt update.
        var checkpoint=Snapshot(r,previous:b.Checkpoint);
        if (r.Status is "pending" or "waiting_materials")
        {
            b.Checkpoint=checkpoint.Steps;
            journal.SaveProgress(checkpoint);
        }
        else
        {
            b.Checkpoint=null;
            journal.Save(checkpoint);
        }
    }

}
