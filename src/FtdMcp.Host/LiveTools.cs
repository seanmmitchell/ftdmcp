using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FtdMcp.Core;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    // Keep false, zero and empty collections. Absent optional fields would otherwise
    // be repeated as null for every block, operation and receipt in an MCP response.
    // DataJson already contains JSON. Validate and write it directly into the reply.
    private sealed class NativeData : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,string value,JsonSerializerOptions options)
            => writer.WriteRawValue(value);
    }

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver=new DefaultJsonTypeInfoResolver
        {
            Modifiers={ info=>
            {
                if (info.Type==typeof(Reply))
                {
                    var data=info.Properties.Single(p=>p.Name==nameof(Reply.DataJson));
                    data.Name="Data";
                    data.CustomConverter=new NativeData();
                }
            } }
        }
    };

    private static string Output(Reply result, Action<JsonObject>? extract=null)
    {
        if (extract==null || result.DataJson==null) return JsonSerializer.Serialize(result,OutputOptions);
        var json=JsonSerializer.SerializeToNode(result,OutputOptions)!;
        if (json["Data"] is JsonObject obj) extract(obj);
        return json.ToJsonString();
    }

    private string Live(Request r) => Output(LiveReply(r));

    private Reply LiveReply(Request r,CancellationToken token=default)
    {
        if (!ResultView.Supported(r.Detail)) return Reply.Fail("Use detail=auto, summary, full or exceptions.");
        r.Protocol = LiveEdits.Protocol;
        var elapsed=Stopwatch.StartNew();
        var result=token.CanBeCanceled && bridge is LocalClient local ? local.Send(r,token) : bridge.Send(r);
        token.ThrowIfCancellationRequested();
        if (result.Ok && result.Protocol!=LiveEdits.Protocol)
        {
            var rejected=Reply.Fail("Use the 0.8 MCP and game mod together. Compare versions with startup_check.");
            if (r.Action=="edit_status")
            {
                // Discard the incompatible payload but keep the evidence for the compatibility report.
                rejected.BridgeReachable=true;
                rejected.Protocol=result.Protocol;
                rejected.ModVersion=result.ModVersion;
                rejected.ModBuild=result.ModBuild;
                rejected.ModInfo=result.ModInfo;
                rejected.DesignerAvailable=result.DesignerAvailable;
            }
            return rejected;
        }
        bool selection=r.Action=="preview_edit" && (r.Remove!=null || r.Replace!=null);
        if (selection || r.Action is "apply_edit" or "undo_edit")
        {
            // The mod may have generated the operation ID. Never re-expand a box while waiting.
            var id=r.OperationId??result.Receipt?.OperationId;
            while (id!=null && result.Receipt?.Status==(selection?"preparing":"pending") && elapsed.ElapsedMilliseconds<230)
            {
                Thread.Sleep(selection?50:20);
                var latest=bridge.Send(new Request { Action="verify_edit", OperationId=id, Protocol=r.Protocol,Detail=r.Detail });
                if (!latest.Ok || latest.Protocol!=r.Protocol || latest.Receipt==null ||
                    latest.Receipt.OperationId!=id || selection && latest.PreviewId!=result.PreviewId) break;
                if (selection)
                {
                    latest.DataJson??=result.DataJson;
                    latest.Suggested=null; // The reviewed receipt already includes each target.
                }
                latest.EngineeringWarnings??=result.EngineeringWarnings;
                latest.ActiveBrief??=result.ActiveBrief;
                result=latest;
            }
        }
        if (r.OperationId!=null && !result.Ok && result.Protocol==0 && result.Message.StartsWith("No reply",StringComparison.Ordinal))
        {
            result.AttemptedOperationId=r.OperationId;
            result.Message+=" Query verify_edit with operationId "+r.OperationId+".";
        }
        return result;
    }

    [McpServerTool(Name="search_blocks", ReadOnly=true), Description("Search installed block names, IDs and inventory categories. Use exact item GUIDs in edits when names are ambiguous. Page via NextOffset.")]
    public string SearchBlocks(string query="", int offset=0) =>
        Live(new Request { Action="search_blocks", Query=query, Offset=offset });

    [McpServerTool(Name="inspect_region", ReadOnly=true), Description("Read a local cell or inclusive min/max box (8192 cells). Default reads support revision, selection IDs and detail=full paging. Use mode=map for occupancy and optional fit [x,y,z]. Keep Data.SnapshotId for mode=reopen or compare on this ship. Maps last up to 10 minutes in Designer. Preview edits against live geometry.")]
    public string InspectRegion(string shipId, int[]? min=null, int[]? max=null, int[]? cell=null,
        string? grid=null, string? revision=null, int offset=0,string? query=null,string? pageToken=null,string? detail=null,
        string? mode=null,string? snapshotId=null,string[]? fields=null,int[]? fit=null,string? support=null)
    {
        if (mode!=null || snapshotId!=null || fields!=null || fit!=null || support!=null)
        {
            if (detail!=null || pageToken!=null || query!=null || revision!=null)
                return Output(Reply.Fail("Map reads cover all cells. Omit detail, pageToken, query and revision."));
            // A distinct action prevents an older mod silently returning a filtered block page.
            return Live(new Request { Action="region_map",ShipId=shipId,Min=min,Max=max,Cell=cell,Grid=grid,
                Plan=mode??(snapshotId==null?"map":"reopen"),SnapshotId=snapshotId,Offset=offset,
                Fields=fields,Fit=fit,Support=support });
        }
        return Live(new Request { Action="inspect_region", ShipId=shipId, Min=min, Max=max, Cell=cell, Grid=grid, Revision=revision, Offset=offset,Query=query,PageToken=pageToken,Detail=detail??(offset>0 || pageToken!=null?"full":"auto") });
    }

    [McpServerTool(Name="find_mounts", ReadOnly=true), Description("Find supported weapon pads and potential arc or clearance issues on this actual ship. Defaults to Twin 40mm Mk-H. Treat Suggested steps as candidates for preview_edit.")]
    public string FindMounts(string shipId,string? query=null,string? grid=null,int[]? cell=null,int offset=0,
        int[]? min=null,int[]? max=null,string? plan=null) =>
        Live(new Request { Action="find_mounts", ShipId=shipId, Query=query, Grid=grid, Cell=cell, Offset=offset, Min=min, Max=max, Plan=plan });

    [McpServerTool(Name="list_resources", ReadOnly=true), Description("Use when first setting up a vessel or before installing components. Check onboard resources, available team supplies, systems and missing connections. Include proposed operations to estimate cost, demand and shortages. Use inspect_systems for detailed connections and operating status.")]
    public string ListResources(string shipId,EditOp[]? operations=null, int[]? cell=null, string? grid=null) =>
        Live(new Request { Action="list_resources", ShipId=shipId, Operations=operations, Cell=cell, Grid=grid });

    [McpServerTool(Name="inspect_systems", ReadOnly=true), Description("Inspect a live vessel. Omit query for all sections or request a compact comma-separated subset of summary, ai, weapons, children, helms, propulsion, power, resources and trial. Optional plan accepts twin_aa, turret, ai, ammunition, power, propulsion, stability, baseline, compare or reset. Supply cell for an assembly anchor. Review Suggested steps with preview_edit.")]
    public string InspectSystems(string shipId,string? plan=null,int[]? cell=null,string? grid=null,
        string? query=null,int offset=0,ShipRequirements? requirements=null) =>
        Live(new Request { Action="inspect_systems", ShipId=shipId, Plan=plan, Query=query, Cell=cell,
            Grid=grid, Offset=offset, Requirements=requirements });

    [McpServerTool(Name="edit_status",ReadOnly=true), Description("Read effective limits, estimated plan capacity and recent recovery reports. Pass the previous Cursor as since to read missed events. Filter by live shipId when needed.")]
    public string EditStatus(string? shipId=null,long since=0) =>
        Live(new Request { Action="edit_status", ShipId=shipId, Since=since });

    [McpServerTool(Name="preview_edit"), Description("Preview related edits as one plan. Local operations automatically split for transport. For manual staging pass operationId, zero-based part and total parts, up to 256 steps each. Pass selectionId alone to preview a complete saved plan named in Truncation. Use remove.selectionId or replace.selectionId from inspect_selection, or use remove for cells or an inclusive min/max box filtered by block name or GUID. Use allBlocks=true only to clear an entire box. Guests use up to 16 explicit operations with requestHost. Review targets, cost, locks and adaptivePlan limits. Keep Receipt.OperationId and PreviewId and apply once.")]
    public string PreviewEdit(string shipId,EditOp[]? operations=null,string? operationId=null,double? budget=null,ShipRequirements? requirements=null,bool requestHost=false,RemovalSelection? remove=null,AdaptivePlan? adaptivePlan=null,int? part=null,int? parts=null,
        [Description("Replace an exact set in one request. Use cells or min/max with block (source name or GUID) and withBlock (destination). Preserves rotation, color and footprint.")] ReplacementSelection? replace=null,string? detail=null,
        [Description("Saved plan ID from a reply's Truncation, instead of operations. Previews every saved step in order.")] string? selectionId=null)
    {
        if (SavedResults.Owns(remove?.SelectionId) || SavedResults.Owns(replace?.SelectionId))
            return Output(SavedResults.Unsupported());
        if (selectionId!=null)
        {
            if (operations!=null || remove!=null || replace!=null || requestHost || part!=null || parts!=null)
                return Output(Reply.Fail("Use selectionId alone for a saved plan. Guest proposals and manual parts require explicit operations."));
            if (!SavedResults.Owns(selectionId))
                return Output(Reply.Fail("Use selectionId for a saved plan. For selected blocks use remove.selectionId or replace.selectionId."));
            if (SavedResults.Current.Find(shipId,selectionId) is not { } saved) return Output(SavedResults.Missing());
            if (!saved.IsPlan) return Output(Reply.Fail("This ID holds report rows. Only a saved plan can be previewed."));
            operations=saved.Rows.Select(row=>row.Deserialize<EditOp>()!).ToArray();
        }
        if ((operations==null?0:1)+(remove==null?0:1)+(replace==null?0:1)!=1 ||
            requestHost && (remove!=null || replace!=null || adaptivePlan!=null || part!=null || parts!=null))
            return Output(Reply.Fail("Choose operations or remove or replace. Guest proposals require explicit operations."));
        var request=new Request { Action="preview_edit", ShipId=shipId, OperationId=operationId, Operations=operations,
            Budget=budget, Requirements=requirements,RequestHost=requestHost,Detail=detail??"auto",Remove=remove,Replace=replace,AdaptivePlan=adaptivePlan,Part=part,Parts=parts };
        if (part!=null || parts!=null) return Live(request);
        // Allocate before sending even a guest proposal or a single-step plan.
        request.OperationId??=Guid.NewGuid().ToString("N");
        if (requestHost || operations==null || operations.Length==0) return Live(request);
        int size=Math.Min(256,operations.Length);
        // Bound bytes as well as step count. Long settings can exceed a packet even for a small plan.
        while (true)
        {
            bool fits=true;
            foreach (var chunk in operations.Chunk(size))
            {
                request.Operations=chunk;
                if (Wire.PacketSize(request)>960*1024) { fits=false; break; }
            }
            if (fits) break;
            if (size==1) return Output(Reply.Fail("One operation exceeds the bridge payload limit."));
            size=Math.Max(1,size/2);
        }
        if (operations.Length<=size) return Live(request);
        request.Parts=(operations.Length-1)/size+1;
        int index=0;
        foreach (var chunk in operations.Chunk(size))
        {
            request.Part=index++;
            request.Operations=chunk;
            var result=LiveReply(request);
            if (!result.Ok || result.Staged!=index || index==request.Parts)
            {
                if (!result.Ok) result.Message+=" Plan "+request.OperationId+" at part "+request.Part+".";
                return Output(result);
            }
        }
        return Output(Reply.Fail("Incomplete plan upload."));
    }

    [McpServerTool(Name="apply_edit", Destructive=true), Description("Apply the entire reviewed batch once with previewId, operationId and shipId. Set confirmSession=true only after explicit player approval for this ship in chat. F8 can approve and apply instead. Include editApproved=true for removal or changes to existing work under that grant. During an approved session pass operations and a fresh stable operationId instead of previewId for immediate reversible edits. Pending means the queue continues automatically. Poll verify_edit with that operationId, never resubmit individual steps.")]
    public string ApplyEdit(string shipId,string operationId,string? previewId=null,bool confirmSession=false,
        bool editApproved=false,EditOp[]? operations=null,double? budget=null,ShipRequirements? requirements=null,string? detail=null) =>
        Live(new Request { Action="apply_edit", Detail=detail??"auto", ShipId=shipId, OperationId=operationId, PreviewId=previewId,
            ConfirmSession=confirmSession, EditApproved=editApproved, Operations=operations, Budget=budget, Requirements=requirements });

    [McpServerTool(Name="verify_edit", ReadOnly=true), Description("Read an operation or wait up to waitMs (0–30000) for review, completion, a blocker or uncertainty. WaitExpired means check the same ID again. While uploading, Staged is the next part to send. Use detail=full for paged steps and readback on up to 16 completed steps, or exceptions for affected steps. Follow NextOffset. Never resubmit pending work.")]
    public async Task<string> VerifyEdit(string operationId,int offset=0,bool? summary=null,string? detail=null,
        string? viewRevision=null,int waitMs=0,CancellationToken cancellationToken=default)
    {
        if (summary!=null && detail!=null) return Output(Reply.Fail("Choose detail or legacy summary, never both."));
        if (waitMs is <0 or >30000) return Output(Reply.Fail("Choose waitMs between 0 and 30000 milliseconds."));
        var request=new Request { Action="verify_edit", OperationId=operationId,Offset=offset,Summary=summary==true,
            ViewRevision=viewRevision, Detail=summary!=null?null:detail??(offset>0?"full":LiveOptions.Current.CompactProgress?"summary":"auto") };
        if (waitMs==0) return Live(request);

        // No lock or outstanding bridge request between observations. Bound even a stalled
        // read, and keep the last complete page intact if the next one misses the deadline.
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(waitMs);
        var token=deadline.Token;
        Reply? latest=null;
        try
        {
            int delay=100;
            while (true)
            {
                var reply=await Task.Run(()=>LiveReply(request,token),token).WaitAsync(token);
                if (!reply.Ok || reply.Receipt is not { } receipt) return Output(reply);
                if (receipt.OperationId!=operationId)
                    return Output(Reply.Fail("Unexpected operation ID. Inspect the original operation before proceeding."));
                // Preflight keeps scanning after an invalid or unfunded row. Selective
                // undo also marks intentionally retained rows skipped from the outset.
                bool Has(string status)=>receipt.Counts?.GetValueOrDefault(status)>0;
                if (receipt.Status is not ("pending" or "preparing") || Has("unknown") || Has("partial") ||
                    Has("cancelled") || receipt.Status=="pending" &&
                    (Has("waiting_materials") || Has("invalid") || receipt.OriginalId==null && Has("skipped")))
                    return Output(reply);
                latest=reply;
                await Task.Delay(delay,token);
                delay=Math.Min(500,delay*2);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            latest??=new Reply { AttemptedOperationId=operationId,
                Message="Wait expired before the first observation. Check the same operation ID again." };
            var result=JsonNode.Parse(Output(latest))!.AsObject();
            result["WaitExpired"]=true;
            return result.ToJsonString();
        }
    }

    [McpServerTool(Name="undo_edit", Destructive=true), Description("Reverse eligible verified changes for originalId on this approved ship. Supply a new stable operationId for the undo request. Include editApproved=true if reversing intentional changes to player work. Other builders' changes are retained.")]
    public string UndoEdit(string shipId,string originalId,string operationId,bool editApproved=false,string[]? originalIds=null,
        string[]? stepKeys=null,bool tuningOnly=false,bool previewOnly=false,
        [Description("For previewOnly=true, pass NextOffset from the previous undo_edit estimate. Omit when executing.")] int offset=0,string? detail=null,string? viewRevision=null) =>
        Live(new Request { Action="undo_edit", ShipId=shipId, OriginalId=originalId, OperationId=operationId, EditApproved=editApproved,
            OriginalIds=originalIds,StepKeys=stepKeys,TuningOnly=tuningOnly,PreviewOnly=previewOnly,Offset=offset,
            Detail=detail??(offset>0?"full":"auto"),ViewRevision=viewRevision });
}
