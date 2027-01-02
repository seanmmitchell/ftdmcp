using System.Text.Json;
using System.Text.Json.Nodes;
using FtdMcp.Core;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace FtdMcp.Host;

// The same boundary serves stdio and HTTP. Keep text content compatible with
// existing callers and serve a structured summary beside the same reply. Both copies stay whole
// and under the configured size. See ResponseLimit.
public static class ClientContract
{
    public static IMcpServerBuilder WithBuilderContract(this IMcpServerBuilder server) =>
        server.WithResources<BuilderGuide>().WithRequestFilters(filters =>
        {
            filters.AddListToolsFilter(next=>async (context,ct)=>
            {
                IdleMemory.Begin();
                try
                {
                    var result=await next(context,ct);
                    result.Tools=result.Tools.Select(Describe).ToList();
                    return result;
                }
                finally { IdleMemory.End(); }
            });
            filters.AddCallToolFilter(next=>async (context,ct)=>
            {
                IdleMemory.Begin();
                try
                {
                    var call=context.Params;
                    // Default binding ignores unknown JSON members. Reject misspelled constraints
                    // before a caller can accidentally select or preview a broader set.
                    if (call?.Arguments is { } args && call.Name is "refine_selection" or "preview_edit")
                    {
                        try
                        {
                            var allowed=call.Name=="refine_selection"?RefineArguments:PreviewArguments;
                            if (args.Keys.Any(key=>!allowed.Contains(key))) throw new JsonException();
                            if (call.Name=="refine_selection")
                            {
                                if (args.TryGetValue("filter",out var filter)) filter.Deserialize<SelectionFilter>(StrictSelectors);
                            }
                            else
                            {
                                if (args.TryGetValue("remove",out var remove)) remove.Deserialize<RemovalSelection>(StrictSelectors);
                                if (args.TryGetValue("replace",out var replace)) replace.Deserialize<ReplacementSelection>(StrictSelectors);
                            }
                        }
                        catch (JsonException)
                        {
                            string field=call.Name=="refine_selection"?"selection filter":"edit selector";
                            return Report(call.Name,new CallToolResult { Content=[new TextContentBlock {
                                Text=JsonSerializer.Serialize(Reply.Fail("Unsupported "+field+". Check field names and types in tools/list. "+
                                    "Use filter.exclude in refine_selection before previewing the resulting selection.")) }] });
                        }
                    }
                    return Report(call?.Name??"",await next(context,ct),call?.Arguments);
                }
                finally { IdleMemory.End(); }
            });
        });

    // The SDK binds these two tools by parameter name. Keep the outer argument
    // checks in sync with the tool methods even before the first tools/list.
    private static HashSet<string> ArgumentsOf(string method) => typeof(BuilderTools).GetMethod(method)!
        .GetParameters().Select(p=>p.Name!).ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> RefineArguments=ArgumentsOf(nameof(BuilderTools.RefineSelection));
    private static readonly HashSet<string> PreviewArguments=ArgumentsOf(nameof(BuilderTools.PreviewEdit));
    private static readonly JsonSerializerOptions StrictSelectors=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    // Don't mutate the SDK's shared tool object. Concurrent HTTP requests can use it.
    public static Tool Describe(Tool source)
    {
        var schema=JsonNode.Parse(source.InputSchema.GetRawText())!.AsObject();
        if (source.Name is "refine_selection" or "preview_edit") schema["additionalProperties"]=false;
        DescribeFields(source.Name,schema);
        var hints=source.Annotations;
        if (source.Name is "inspect_systems" or "commission_ship")
            hints=new ToolAnnotations { ReadOnlyHint=false, DestructiveHint=false, OpenWorldHint=false };
        var description=source.Description;
        if (source.Name=="list_schematics")
            description=Startup.Local.PresetCount is int count
                ? $"List {count} read-only baselines. {description}"
                : "Local preset catalog unavailable. Run startup_check for recovery.";
        return new Tool
        {
            Name=source.Name,Title=source.Title,Description=description,
            Annotations=hints,Icons=source.Icons,Meta=source.Meta,
            InputSchema=JsonSerializer.SerializeToElement(schema), OutputSchema=source.OutputSchema
        };
    }

    private static void DescribeFields(string tool,JsonObject schema)
    {
        if (schema["properties"] is not JsonObject fields) return;
        foreach (var (key,node) in fields)
        {
            if (node is not JsonObject field) continue;
            field["description"]??=Description(tool,key);
            if (key is "cell" or "min" or "max" or "fit" or "attachTo" or "destination" or "controllerCell" or "mainframeCell")
            {
                field["minItems"]=3;
                field["maxItems"]=3;
            }
            if (key=="cells" && field["items"] is JsonObject point)
            {
                point["minItems"]=3;
                point["maxItems"]=3;
                if (tool=="preview_edit") { field["minItems"]=1; field["maxItems"]=8192; }
            }
            if (key=="sample") { field["minimum"]=1; field["maximum"]=16; }
            if (key=="minimumHealthPercent") { field["minimum"]=0; field["maximum"]=100; }
            if (key=="rotation") { field["minimum"]=0; field["maximum"]=23; }
            if (key is "offset" or "budget" or "part" or "since") field["minimum"]=0;
            if (key=="parts") field["minimum"]=1;
            if (key is "yawAssist" or "maxYawAssist" or "surfaceScale") { field["minimum"]=0; field["maximum"]=1; }
            if (key=="wheelSteeringAngle") { field["minimum"]=0; field["maximum"]=90; }
            if (key=="sampleSeconds") { field["minimum"]=2; field["maximum"]=120; }
            if (key=="reservePercent") { field["minimum"]=0; field["maximum"]=100; }
            if (key=="durationSeconds") { field["minimum"]=1; field["maximum"]=300; }
            string? choices=(tool,key) switch
            {
                (_,"detail")=>"auto summary full exceptions",
                ("inspect_region","mode")=>"map reopen compare",
                ("inspect_region","support")=>"none below any",
                ("refine_selection","mode")=>"filter union intersection subtract",
                (_,"vehicleProfile" or "profile")=>"surface_ship hydrofoil submarine aircraft hovercraft land",
                (_,"manualController")=>"waterSimple air",
                (_,"action")=>"place rotate remove replace configure prefab",
                ("inspect_geometry","view")=>"plan profile section",
                ("adjust_ship","adjustment")=>"longer shorter wider narrower",
                ("design_brief","mode")=>"read set clear copy load",
                ("restore_design","mode")=>"capture plan",
                ("combat_telemetry","mode")=>"start read stop reset",
                ("preview_deck","material")=>"metal wood alloy",
                ("fair_hull","material")=>"alloy metal",
                _=>null
            };
            if (choices!=null)
            {
                var values=JsonSerializer.SerializeToNode(choices.Split(' '))!.AsArray();
                if (field["type"] is JsonArray types && types.Any(t=>t?.ToString()=="null")) values.Add(null);
                field["enum"]=values;
            }
            DescribeFields(tool,field);
            if (field["items"] is JsonObject items) DescribeFields(tool,items);
        }
    }

    private static string Description(string tool,string key)=>key switch
    {
        "waitMs"=>"Wait up to 30000 ms for a reviewable preview, completion or a blocker. Zero reads immediately.",
        "detail"=>"Auto summarizes large results. Request summary, full or exceptions. Use inspect_selection or verify_edit with the returned ID for omitted rows.",
        "selectionId" when tool=="inspect_selection"=>"Frozen selection on this ship, or a saved plan or list named in Truncation.",
        "selectionId" or "otherSelectionId"=>"Frozen selection on this ship and in this session. Use inspect_selection before editing.",
        "sample"=>"Deterministic first 1 to 16 members. Omit for paging.",
        "viewRevision"=>"Repeat Display.ViewRevision on later exception pages. Restart at offset 0 if changed.",
        "filter"=>"Inclusive bounds touch any occupied cell unless fullyContained. Exclusions always reject the whole touched root. validOnly drops unavailable or changed members.",
        "target"=>"Target returned by inspect_construct. Refresh after focus changes.",
        "shipId"=>"Live team ship ID from list_ships. Refresh after reload.",
        "ships"=>"Each member takes exactly one of designId, fileId or shipId.",
        "fileId"=>"Current personal blueprint ID from list_blueprints.",
        "designId"=>"Fleet preset ID from list_schematics.",
        "sourceShipId"=>"Live ship whose brief should be copied.",
        "previewId"=>"Exact ID of the current reviewed preview. Adjustments issue a new ID.",
        "operationId"=>"Stable ID for this operation. Reuse on retry or verification.",
        "originalId"=>"Completed original operation ID to undo on this ship.",
        "originalIds"=>"Additional completed operation IDs for the same ship and session.",
        "stepKeys"=>"Limit undo to these original step keys. Preview eligibility first.",
        "tuningOnly"=>"Restrict undo to eligible tuning changes.",
        "previewOnly"=>"Estimate reversible steps without executing undo.",
        "part"=>"Zero-based upload part index. Omit both part fields for automatic staging.",
        "parts"=>"Total parts for this plan. Use a stable operationId across all parts.",
        "since"=>"Previous edit_status Cursor for fetching subsequent recovery reports.",
        "adaptivePlan"=>"Explicit local adjustment policy to include in the review. Omit to grant no adaptive actions.",
        "tuning"=>"Proposed vehicle-wide drive and steering limits. Omit to skip drive planning.",
        "promoteTuning"=>"Requires explicit approval to adopt these temporary settings as the saved baseline.",
        "tuningRevision"=>"Reviewed revision for promotion or, with promoteTuning=false, explicit retirement of missing drives listed by a refused save.",
        "drives"=>"Specific drive roots permitted to adapt. Review every target.",
        "exclude" when tool=="refine_selection"=>"Exclude members touching any of these inclusive grid boxes.",
        "exclude"=>"Drive roots excluded from tuning.",
        "yawAssist"=>"Requested differential steering strength from 0 to 1.",
        "maxYawAssist"=>"Upper bound on yaw assistance from 0 to 1.",
        "targetTurnRate"=>"Target heading change in degrees per second. Requires maxYawAssist.",
        "sampleSeconds"=>"Sampling interval in seconds, 2–120.",
        "minPowerFraction"=>"Minimum fraction of baseline power, greater than 0 through 1.",
        "maxPowerFraction"=>"Maximum fraction of baseline power, 1–2.",
        "powerLimit"=>"Maximum requested native power scale. Positive and at most 100.",
        "wheelSteeringAngle"=>"Maximum wheel steering angle in degrees, 0–90.",
        "surfaceScale"=>"Control surface response from 0 to 1.",
        "planId"=>"ID of the linked build plan on this ship.",
        "confirmSession"=>"True only after explicit player approval for this ship.",
        "editApproved"=>"Approved changes to existing work, subject to session and host permissions.",
        "confirmSave"=>"Explicit confirmation to save this named copy.",
        "confirmSnapshot"=>"Explicit approval to capture this grid baseline.",
        "requestHost"=>"Guest proposal only. Requires 1–16 explicit operations and host confirmation.",
        "revoke"=>"End this ship's editing grant and cancel unsent steps.",
        "override"=>"Bypass the fleet preview quantity and block budgets for this request.",
        "allowClearFirst"=>"Permit planning removals before replacements. Check risk of gaps.",
        "grid" when tool=="refine_selection"=>"Restrict to a grid from the source selection. Omit to retain its grid scope.",
        "grid"=>"Grid ID from inspect_systems. Defaults to the main hull.",
        "min"=>"Inclusive minimum grid cell [x,y,z] in metres.",
        "max"=>"Inclusive maximum grid cell [x,y,z] in metres.",
        "cell"=>tool=="fit_propulsion"?"Starboard propeller anchor [x,y,z] in metres.":"Local grid cell [x,y,z] in metres. Use a block root for edits.",
        "cells"=>"Local [x,y,z] cells. Repeated hits on a multi-cell block count once.",
        "allBlocks"=>"True only to select all complete blocks in the box. Omit block.",
        "remove"=>"Bulk removal instead of operations. Use cells or min/max with block or allBlocks.",
        "replace"=>"Bulk replacement instead of operations. Include withBlock and a source selection.",
        "withBlock"=>"Exact installed name or GUID of the target block with matching footprint.",
        "destination"=>"New minimum corner of the assembly [x,y,z] in grid metres.",
        "block"=>"Exact installed item name or GUID from search_blocks.",
        "build"=>"Enter native build mode after selecting the ship.",
        "controllerCell"=>"Manual helm root on the main grid [x,y,z].",
        "mainframeCell"=>"AI mainframe root on the main grid [x,y,z].",
        "attachTo"=>"Target grid cell [x,y,z] for a connector orientation.",
        "rotation"=>"Native rotation index 0–23. Omit when using orientation.",
        "orientation"=>"Named alignment such as connector or outward. Supply attachTo where needed.",
        "facing"=>"Local direction such as forward, aft, up, down, port or starboard.",
        "expectedBlock"=>"Block identity and state from inspect_region. Reject changed targets.",
        "expectedRevision"=>"Guard the target and neighbors using the returned block revision.",
        "operations"=>"Ordered edit steps. Use dependsOn for prerequisites and batch related changes.",
        "key"=>"Unique step ID within this batch, up to 64 characters.",
        "action"=>"Native edit action for this step.",
        "priority"=>"Higher values run first after prerequisites are met.",
        "dependsOn"=>"Keys of steps that must first verify successfully.",
        "color"=>"Palette index 0–31 for new placements.",
        "budget"=>"Maximum material expenditure across this operation.",
        "offset"=>"Zero-based page start. Use the preceding NextOffset.",
        "pageToken"=>"Stable region page token from the previous response. Keep the original filters and revision.",
        "summary"=>"Compact progress and exceptions. Omit for full readback.",
        "revision"=>"Previous revision from the same inspection and filters.",
        "snapshotId" when tool=="inspect_region"=>"Frozen map ID. Reopen or compare with the same shipId and omit bounds.",
        "snapshotId"=>"Baseline ID returned by restore_design on this live grid.",
        "mode" when tool=="inspect_region"=>"Map saves occupancy. Reopen reads the frozen map. Compare scans again and returns a new map and root differences.",
        "fields"=>"Optional root columns: cell, name, guid, rotation, color, size, clipped, expectedBlock. Omit for just the map.",
        "fit"=>"Positive [x,y,z] dimensions of an empty box. Returns a mask of candidate minimum corners.",
        "support"=>"With fit, require contact below (-Y), on any face, or none (default). Contact is geometric only.",
        "assembly"=>"Saved assembly name from list_assemblies.",
        "name"=>"Name of this copy or saved assembly.",
        "beam"=>"Hull beam in metres.",
        "length"=>"Length in metres.",
        "width"=>"Odd deck width in metres, 1–9.",
        "material"=>"Construction material for this design.",
        "adjustment"=>"Dimension change to the pending preset.",
        "member"=>"One-based position in a pending fleet. Omit for a single preset.",
        "requirements"=>"Constraints that this design or edit must respect.",
        "limits"=>"Mandatory hull constraints for the ship.",
        "fixedBeam"=>"Required beam in metres.",
        "fixedLength"=>"Required hull length in metres.",
        "minPadDiameter"=>"Smallest permitted mounting pad diameter in metres.",
        "maxPumps"=>"Maximum number of air pumps.",
        "vesselClass"=>"Requested vessel class for design assessment.",
        "roundedHull"=>"Prefer rounded exterior surfaces.",
        "walkable"=>"Assess crew access and passages.",
        "preserveSymmetry"=>"Preserve mirrored placement about the centerline.",
        "protectedMainframe"=>"Request protection for the AI mainframe.",
        "minimumPowerReservePercent"=>"Desired engine power reserve from 0 to 100 percent.",
        "repairBots"=>"Requested number of repair bots.",
        "primaryWeaponSlot"=>"Requested primary weapon control slot.",
        "clearCells"=>"Main grid cells [x,y,z] to keep unobstructed.",
        "settings"=>"Requested configuration values as strings. Use describe_block for accepted keys.",
        "query"=>tool=="inspect_systems"?"Comma-separated system sections. Omit for all.":"Filter results by name or search terms.",
        "plan"=>"Optional planning action. Omit for ordinary inspection.",
        "mode"=>"Select the action described by this tool. Review before changing stored state.",
        "brief"=>"Complete design requirements and protected areas for this ship.",
        "recipe"=>"Comma-separated missile component IDs or exact installed names.",
        "slots"=>"Number of missile component slots.",
        "size"=>"Missile size for the proposed recipe.",
        "catalog"=>"Include available component IDs and ranges.",
        "targetCoolingRpm"=>"Desired sustained rounds per minute for cooler planning.",
        "durationSeconds"=>"Telemetry window in game seconds, 1–300.",
        "view"=>"Projection axis for the inspected volume.",
        "image"=>"Include an orthographic PNG with the text result.",
        "centerX" or "centrelineX"=>"Grid centerline X coordinate in metres.",
        "planeX"=>"Grid X coordinate of the mirror plane in metres.",
        "transitionLength"=>"Requested hull transition length in metres, 1–4.",
        "vehicleProfile" or "profile"=>"Vehicle type used for controller and AI planning.",
        "manualController"=>"Native manual helm mode to propose.",
        "targetFreeboard"=>"Desired deck height above the water in metres.",
        "deckY"=>"Local Y coordinate of the deck in metres.",
        "diameter"=>"Diameter of each propeller in metres, 1, 2 or 3.",
        "reservePercent"=>"Keep this percentage of engine capacity available, 0–100.",
        "powerScale"=>"Requested native drive scale. Omit for automatic budgeting.",
        "circular"=>"Select the circular propeller variant where available.",
        _=>string.Concat(key.Select(c=>char.IsUpper(c)?" "+char.ToLowerInvariant(c):c.ToString())).Trim()+"."
    };

    public static CallToolResult Report(string tool,CallToolResult result,IDictionary<string,JsonElement>? arguments=null,
        int? limitBytes=null,SavedResults? store=null)
    {
        if (result.Content.FirstOrDefault() is not TextContentBlock text) return result;
        if (!text.Text.TrimStart().StartsWith('{')) return result;
        using var doc=JsonDocument.Parse(text.Text);
        var data=doc.RootElement;
        if (!data.TryGetProperty("Ok",out var ok)) return result;
        bool failed=result.IsError==true || ok.ValueKind==JsonValueKind.False;
        result.IsError=failed;
        var summary=new JsonObject { ["ok"]=!failed, ["tool"]=tool };
        if (tool=="inspect_region" && data.TryGetProperty("Data",out var map) && map.ValueKind==JsonValueKind.Object &&
            map.TryGetProperty("SnapshotId",out _))
            foreach (var key in new[]{"SnapshotId","Revision","ShipId","Grid","ExpiresUtc","FitCount","Occupied","Total"})
                if (map.TryGetProperty(key,out var value) && value.ValueKind!=JsonValueKind.Null)
                    summary[JsonNamingPolicy.CamelCase.ConvertName(key)]=JsonNode.Parse(value.GetRawText());
        if (data.TryGetProperty("WaitExpired",out var expired)) summary["waitExpired"]=expired.GetBoolean();
        if (data.TryGetProperty("AttemptedOperationId",out var attempted) && attempted.ValueKind==JsonValueKind.String)
            summary["operationId"]=attempted.GetString();
        string? message=data.TryGetProperty("Message",out var msg)?msg.GetString():null;
        string? status=null;
        bool unknownSteps=false,readbackConcern=false;
        if (data.TryGetProperty("EngineeringWarnings",out var warnings) && warnings.ValueKind==JsonValueKind.Array &&
            warnings.GetArrayLength()!=0)
            summary["engineeringWarnings"]=JsonNode.Parse(warnings.GetRawText());
        if (data.TryGetProperty("Receipt",out var receipt) && receipt.ValueKind==JsonValueKind.Object)
        {
            if (receipt.TryGetProperty("Status",out var state)) status=state.GetString();
            if (receipt.TryGetProperty("OperationId",out var id)) summary["operationId"]=id.GetString();
            if (receipt.TryGetProperty("ShipId",out var ship) && !string.IsNullOrEmpty(ship.GetString()))
                summary["shipId"]=ship.GetString();
            if (receipt.TryGetProperty("Counts",out var counts) && counts.ValueKind==JsonValueKind.Object)
            {
                summary["counts"]=JsonNode.Parse(counts.GetRawText());
                unknownSteps=counts.TryGetProperty("unknown",out var n) && n.GetInt32()>0;
            }
            if (receipt.TryGetProperty("Steps",out var rows) && rows.ValueKind==JsonValueKind.Array)
            {
                var observations=new Dictionary<string,int>();
                foreach (var row in rows.EnumerateArray())
                {
                    if (!row.TryGetProperty("CurrentStatus",out var current) || current.ValueKind!=JsonValueKind.String) continue;
                    var observed=current.GetString()!;
                    observations[observed]=observations.GetValueOrDefault(observed)+1;
                    if (observed is not ("verified" or "reversed") ||
                        !row.TryGetProperty("Status",out var recorded) || observed!=recorded.GetString())
                        readbackConcern=true;
                }
                if (observations.Count>0) summary["readbackCounts"]=JsonSerializer.SerializeToNode(observations);
            }
            if (receipt.TryGetProperty("Recoveries",out var recovered)) summary["recoveries"]=recovered.GetInt32();
        }
        if (data.TryGetProperty("Display",out var display) && display.ValueKind==JsonValueKind.Object)
            foreach (var field in display.EnumerateObject())
                summary[JsonNamingPolicy.CamelCase.ConvertName(field.Name)]=JsonNode.Parse(field.Value.GetRawText());
        if (data.TryGetProperty("Selection",out var selection) && selection.ValueKind==JsonValueKind.Object)
            foreach (var field in selection.EnumerateObject())
                summary[JsonNamingPolicy.CamelCase.ConvertName(field.Name)]=JsonNode.Parse(field.Value.GetRawText());
        if (data.TryGetProperty("PreviewId",out var preview)) summary["previewId"]=preview.GetString();
        if (data.TryGetProperty("NextOffset",out var offset) && offset.ValueKind==JsonValueKind.Number)
            summary["nextOffset"]=offset.GetInt32();
        if (data.TryGetProperty("Cursor",out var cursor) && cursor.ValueKind==JsonValueKind.Number)
            summary["cursor"]=cursor.GetInt64();
        summary["status"]=status??(failed?"rejected":"ok");
        summary["message"]=message;
        if (status=="preview")
            summary["nextAction"]=summary["readTool"]?.ToString()=="undo_edit"?
                "Review eligible and blocked changes. Execution rechecks eligibility.":
                "Check the preview, warnings and permissions. Review omitted steps with verify_edit before applying.";
        if (status=="uploading" && !failed && data.TryGetProperty("Staged",out var staged) &&
            data.TryGetProperty("Parts",out var parts))
        {
            summary["nextPart"]=staged.GetInt32();
            summary["parts"]=parts.GetInt32();
            summary["nextAction"]="Continue preview_edit with the same ID and unchanged parts, or cancel the upload. Do not apply yet.";
        }
        else if (status is "pending" or "preparing" or "waiting_materials" or "unknown" or "partial" || failed || unknownSteps || readbackConcern)
        {
            bool uncertain=status=="unknown" || unknownSteps || readbackConcern || message?.StartsWith("No reply",StringComparison.Ordinal)==true;
            summary["safeToReplay"]=false;
            summary["nextAction"]=uncertain ?
                "Inspect the ship and reconcile the original operation ID. Do not replay uncertain work." :
                status is "pending" or "preparing" or "waiting_materials" ?
                "Poll verify_edit using this operation ID." :
                status=="partial" ?
                "Review the counts and inspect individual results with verify_edit and summary=false. Do not replay the batch." :
                "Check the reported reason, current ship and tool inputs before revising the request.";
        }
        if (summary.ContainsKey("waitExpired"))
        {
            summary["safeToReplay"]=false;
            summary["nextAction"]="Call verify_edit with the same operation ID. Do not resubmit.";
        }
        if (failed && message == Startup.CatalogRecovery) summary["nextAction"]=message;
        if (tool is "inspect_construct" or "edit_status")
        {
            var diagnostics=Startup.Describe(new Reply {
                Ok=!failed,
                BridgeReachable=data.TryGetProperty("BridgeReachable",out var reached)?reached.Deserialize<bool?>():null,
                ModVersion=data.TryGetProperty("ModVersion",out var v)?v.GetString():null,
                ModBuild=data.TryGetProperty("ModBuild",out var b)?b.GetString():null,
                Protocol=data.TryGetProperty("Protocol",out var protocol)?protocol.GetInt32():0,
                ModInfo=data.TryGetProperty("ModInfo",out var info)?info.Deserialize<BuildInfo>():null,
                DesignerAvailable=data.TryGetProperty("DesignerAvailable",out var active)?active.Deserialize<bool?>():null
            });
            diagnostics["guidance"]=diagnostics["nextAction"]!.GetValue<string>();
            if (failed && diagnostics["status"]!.GetValue<string>() != "ready")
                summary["nextAction"]=diagnostics["guidance"]!.GetValue<string>();
            summary["compatibility"]=diagnostics;
        }
        // Some clients show the model only structured content. Without the original
        // reply they lose ship rows, component readings, suggestions and receipts.
        var reply=JsonNode.Parse(text.Text)!.AsObject();
        int limit=limitBytes??LiveOptions.Current.ResponseKiB*1024;
        // The status, warnings and replay guidance above describe the complete reply. Trim only
        // afterwards so that an omitted row cannot hide uncertain work.
        int start=receipt.ValueKind==JsonValueKind.Object && receipt.TryGetProperty("Offset",out var first)?first.GetInt32():
            arguments!=null && arguments.TryGetValue("offset",out var at) && at.ValueKind==JsonValueKind.Number && at.TryGetInt32(out int n0)?n0:0;
        string? scope=arguments!=null && arguments.TryGetValue("shipId",out var owner) && owner.ValueKind==JsonValueKind.String?
            owner.GetString():null;
        var trimmed=ResponseLimit.Fit(tool,reply,limit,ResponseLimit.Size(summary)+64,start,scope,store??SavedResults.Current);
        if (trimmed!=null)
        {
            result.Content[0]=new TextContentBlock { Text=trimmed.ToJsonString() };
            if (trimmed["NextOffset"] is { } next) summary["nextOffset"]=next.DeepClone();
            if (trimmed["Display"] is JsonObject shown)
                foreach (var key in new[]{"Returned","DetailsOmitted"})
                    if (shown[key] is { } value) summary[JsonNamingPolicy.CamelCase.ConvertName(key)]=value.DeepClone();
            if (reply["Selection"]==null && trimmed["Selection"] is JsonObject saved)
                summary["selectionId"]=saved["SelectionId"]!.DeepClone();
        }
        summary["reply"]=trimmed??reply;
        // Repeat the notice last. Some clients show only the end of a long result.
        if (trimmed?["Truncation"] is { } notice) summary["truncation"]=notice.DeepClone();
        result.StructuredContent=JsonSerializer.SerializeToElement(summary);
        return result;
    }

    internal static readonly int ToolCount=typeof(BuilderTools).GetMethods().Count(m=>
        m.IsDefined(typeof(ModelContextProtocol.Server.McpServerToolAttribute),false));
}
