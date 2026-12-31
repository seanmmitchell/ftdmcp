using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FtdMcp.Core;
using FtdMcp.Host;
using ModelContextProtocol.Protocol;

internal static class ResponseLimitChecks
{
    private const int Limit=8192;

    private static void Require(bool value,string message)
    {
        if (!value) throw new Exception("Response limit test failed: "+message);
    }

    private static CallToolResult Report(string tool,JsonNode reply,int offset=0,string? ship="ship",
        SavedResults? store=null,int limit=Limit)
    {
        var arguments=new Dictionary<string,JsonElement> { ["offset"]=JsonSerializer.SerializeToElement(offset) };
        if (ship!=null) arguments["shipId"]=JsonSerializer.SerializeToElement(ship);
        return ClientContract.Report(tool,new CallToolResult { Content=[new TextContentBlock { Text=reply.ToJsonString() }] },
            arguments,limit,store??new SavedResults());
    }

    // Every trimmed result must parse, match in both copies, stay under the limit and end with the notice.
    private static JsonObject Read(CallToolResult result,int limit=Limit)
    {
        string text=((TextContentBlock)result.Content[0]).Text;
        var reply=JsonNode.Parse(text)!.AsObject();
        var structured=JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!.AsObject();
        Require(JsonNode.DeepEquals(reply,structured["reply"]),"text and structured replies differ");
        int size=Encoding.UTF8.GetByteCount(structured.ToJsonString());
        Require(Encoding.UTF8.GetByteCount(text)<=limit && size<=limit,"reply is over the limit at "+size);
        if (reply["Truncation"]!=null)
            Require(reply.Last().Key=="Truncation" && structured.Last().Key=="truncation" &&
                JsonNode.DeepEquals(structured["truncation"],reply["Truncation"]) &&
                reply["Truncation"]!["Error"]!.GetValue<string>().Contains("complete"),"notice is not last");
        return reply;
    }

    private static JsonObject Block(int i) => new() { ["Key"]=i,["Name"]="Poutre d'acier \u00e9\u8239 "+i,
        ["Cell"]=new JsonArray(i,0,-i),["Health"]=960.000061,["Settings"]=new JsonObject { ["name"]=new string('x',i%7*20) } };

    private static JsonArray Rows(int from,int count) => new(Enumerable.Range(from,Math.Max(0,count)).Select(i=>(JsonNode)Block(i)).ToArray());

    public static void Pages()
    {
        var small=new JsonObject { ["Ok"]=true,["Data"]=new JsonObject { ["Blocks"]=Rows(0,3) } };
        var same=Report("search_blocks",small);
        Require(((TextContentBlock)same.Content[0]).Text==small.ToJsonString() &&
            !same.StructuredContent!.Value.TryGetProperty("truncation",out _),"small reply changed");

        // Follow NextOffset exactly as an agent would. Each row appears once, in order and unmodified.
        foreach (var (tool,total,page) in new[]{("search_blocks",131,96),("inspect_region",75,24),("inspect_damage",50,24)})
        {
            string list=tool=="inspect_damage"?"Entries":"Blocks";
            var seen=new List<JsonNode>();
            int offset=0,calls=0;
            while (true)
            {
                int count=Math.Min(page,total-offset);
                var source=new JsonObject { ["Ok"]=true,["Message"]="Page",
                    ["Display"]=new JsonObject { ["DetailUsed"]="full",["Total"]=total,["Returned"]=count,["DetailsOmitted"]=count<total },
                    ["Data"]=new JsonObject { ["PageToken"]="token",[list]=Rows(offset,count),["Removed"]=new JsonArray() } };
                if (offset+count<total) source["NextOffset"]=offset+count;
                var result=Report(tool,source,offset);
                var reply=Read(result);
                var rows=reply["Data"]![list]!.AsArray();
                Require(rows.Count>0 && reply["Display"]!["Returned"]!.GetValue<int>()==rows.Count &&
                    result.StructuredContent!.Value.GetProperty("returned").GetInt32()==rows.Count,"returned count is wrong");
                seen.AddRange(rows.Select(r=>r!.DeepClone()));
                Require(++calls<100,"paging made no progress");
                if (reply["NextOffset"] is not { } next) break;
                Require(result.StructuredContent!.Value.GetProperty("nextOffset").GetInt32()==next.GetValue<int>() &&
                    next.GetValue<int>()==offset+rows.Count,"next offset skips or repeats rows");
                offset=next.GetValue<int>();
            }
            Require(seen.Count==total && seen.Select((r,i)=>JsonNode.DeepEquals(r,Block(i))).All(ok=>ok),tool+" rows lost or altered");
        }

        // Sections of different lengths share one offset.
        var sizes=new Dictionary<string,int> { ["Weapons"]=9,["Children"]=61,["Helms"]=2 };
        var sections=sizes.Keys.ToDictionary(k=>k,_=>0);
        for (int offset=0,calls=0;;)
        {
            var data=new JsonObject();
            foreach (var (key,total) in sizes) data[key]=Rows(offset,Math.Min(24,total-offset));
            var source=new JsonObject { ["Ok"]=true,["Data"]=data };
            if (offset+24<61) source["NextOffset"]=offset+24;
            var reply=Read(Report("inspect_systems",source,offset));
            foreach (var key in sizes.Keys)
                foreach (var row in reply["Data"]![key]!.AsArray())
                    Require(JsonNode.DeepEquals(row,Block(sections[key]++)),key+" repeated or skipped a row");
            Require(++calls<100,"section paging made no progress");
            if (reply["NextOffset"] is not { } next) break;
            offset=next.GetValue<int>();
        }
        Require(sizes.All(p=>sections[p.Key]==p.Value),"uneven sections lost rows");

        // Map columns are parallel arrays and must stay aligned.
        var map=Read(Report("inspect_region",new JsonObject { ["Ok"]=true,["Data"]=new JsonObject { ["SnapshotId"]="map",
            ["Occupancy"]=new string('#',1000),["Columns"]=new JsonObject { ["cell"]=new JsonArray(Enumerable.Range(0,256)
                .Select(i=>(JsonNode)new JsonArray(i,1,2)).ToArray()),["name"]=new JsonArray(Enumerable.Range(0,256)
                .Select(i=>(JsonNode)("Metal beam with a longer installed name "+i)).ToArray()) } } }));
        var columns=map["Data"]!["Columns"]!;
        int kept=columns["cell"]!.AsArray().Count;
        Require(kept is >0 and <256 && columns["name"]!.AsArray().Count==kept && map["NextOffset"]!.GetValue<int>()==kept &&
            map["Data"]!["Occupancy"]!.GetValue<string>().Length==1000 &&
            map["Truncation"]!["NextAction"]!.GetValue<string>().Contains("reopen"),"map columns lost alignment");

        // Sweep sizes around the limit. Off-by-a-few-bytes errors only show at the boundary.
        for (int count=1;count<=96;count+=5)
            for (int pad=0;pad<=600;pad+=37)
            {
                var data=new JsonObject { ["Blocks"]=Rows(0,count),["Note"]=new string('n',pad*5),
                    ["Gaps"]=new JsonArray(Enumerable.Range(0,pad/4).Select(i=>(JsonNode)("Missing link "+i)).ToArray()) };
                var reply=Read(Report("search_blocks",new JsonObject { ["Ok"]=true,["Data"]=data }));
                Require(reply["Truncation"]?["Oversize"]==null && reply["Data"]!["Blocks"]!.AsArray().Count>0,"boundary "+count+"/"+pad);
            }

        // One object larger than the limit is sent complete with a warning.
        string huge=new('y',20000);
        var single=Report("search_blocks",new JsonObject { ["Ok"]=true,["Data"]=new JsonObject {
            ["Blocks"]=new JsonArray(new JsonObject { ["Text"]=huge },Block(1)) } });
        var whole=JsonNode.Parse(((TextContentBlock)single.Content[0]).Text)!;
        Require(whole["Data"]!["Blocks"]!.AsArray().Count==1 && whole["Data"]!["Blocks"]![0]!["Text"]!.GetValue<string>()==huge &&
            whole["NextOffset"]!.GetValue<int>()==1 && whole["Truncation"]!["Oversize"]!=null,"single large object was clipped");
    }

    private sealed class PlanBridge : IBuilder
    {
        public List<EditOp> Received=new();
        public Reply Send(Request r)
        {
            Received.AddRange(r.Operations??[]);
            bool last=r.Parts==null || r.Part==r.Parts-1;
            return new Reply { Ok=true,Protocol=LiveEdits.Protocol,Staged=r.Part+1,Parts=r.Parts,
                Receipt=new() { OperationId=r.OperationId!,ShipId=r.ShipId!,Status=last?"preview":"uploading" } };
        }
    }

    public static void Plans()
    {
        var plan=Enumerable.Range(0,300).Select(i=>new EditOp { Key="step-"+i,Block="Alloy beam",Cell=[i,1,-2],Rotation=i%24,
            DependsOn=i==0?[]:["step-"+(i-1)],Settings=i%5==0?new() { ["name"]="Pi\u00e8ce "+i }:null }).ToArray();
        var source=new Reply { Ok=true,Message="Review Suggested with preview_edit.",Suggested=plan };
        var store=SavedResults.Current;
        var result=Report("move_assembly",JsonSerializer.SerializeToNode(source)!,store:store);
        var reply=Read(result);
        var omitted=reply["Truncation"]!["Omitted"]![0]!;
        string id=omitted["SelectionId"]!.GetValue<string>();
        Require(!reply.ContainsKey("Suggested") && omitted["Path"]!.GetValue<string>()=="Suggested" &&
            omitted["Total"]!.GetValue<int>()==300 && result.IsError==false && id.StartsWith("plan_") &&
            reply["Selection"]!["SelectionId"]!.GetValue<string>()==id &&
            result.StructuredContent!.Value.GetProperty("selectionId").GetString()==id,"plan was not replaced by a selection");

        var bridge=new PlanBridge();
        var tools=new BuilderTools(bridge);
        var preview=JsonSerializer.Deserialize<Reply>(tools.PreviewEdit("ship",selectionId:id))!;
        Require(preview.Ok && preview.Receipt?.Status=="preview" &&
            JsonSerializer.Serialize(bridge.Received)==JsonSerializer.Serialize(plan),"saved plan changed before preview");

        var paged=new List<EditOp>();
        for (int offset=0,calls=0;;)
        {
            var page=Read(Report("inspect_selection",JsonNode.Parse(tools.InspectSelection("ship",id,offset))!,offset,store:store));
            paged.AddRange(page["Data"]!["Members"].Deserialize<EditOp[]>()!);
            Require(++calls<100,"plan paging made no progress");
            if (page["NextOffset"] is not { } next) break;
            offset=next.GetValue<int>();
        }
        Require(JsonSerializer.Serialize(paged)==JsonSerializer.Serialize(plan),"saved plan pages differ");

        bridge.Received.Clear();
        bool Refused(string text,string reason) => JsonSerializer.Deserialize<Reply>(text) is { Ok:false } r && r.Message.Contains(reason);
        Require(Refused(tools.PreviewEdit("other",selectionId:id),"unavailable") &&
            Refused(tools.PreviewEdit("ship",selectionId:"sel_live"),"remove.selectionId") &&
            Refused(tools.PreviewEdit("ship",[plan[0]],selectionId:id),"alone") &&
            Refused(tools.PreviewEdit("ship",selectionId:id,requestHost:true),"alone") &&
            Refused(tools.PreviewEdit("ship",remove:new() { SelectionId=id }),"not live blocks") &&
            Refused(tools.PreviewEdit("ship",replace:new() { SelectionId=id,WithBlock="Metal" }),"not live blocks") &&
            Refused(tools.RefineSelection("ship",id),"not live blocks") &&
            Refused(tools.RefineSelection("ship","sel_live",otherSelectionId:id),"not live blocks") &&
            tools.InspectGeometry("ship",selectionId:id).IsError==true && bridge.Received.Count==0,"a saved plan was misused");
        Require(JsonSerializer.Deserialize<Reply>(tools.ReleaseSelection("ship",id))!.Ok &&
            Refused(tools.PreviewEdit("ship",selectionId:id),"unavailable"),"released plan remained");

        // Report rows can be paged by ID but never previewed.
        var rows=Read(Report("inspect_region",new JsonObject { ["Ok"]=true,["Data"]=new JsonObject {
            ["Blocks"]=Rows(0,60),["Removed"]=new JsonArray(new JsonArray(1,2,3)) } },store:store));
        string report=rows["Truncation"]!["Omitted"]![0]!["SelectionId"]!.GetValue<string>();
        Require(!rows["Data"]!.AsObject().ContainsKey("Blocks") && !rows.ContainsKey("NextOffset") &&
            Refused(tools.PreviewEdit("ship",selectionId:report),"report rows"),"report rows treated as a plan");

        // These suggestions belong to the current page, so the page offset must not move.
        var pads=Read(Report("inspect_missiles",new JsonObject { ["Ok"]=true,["NextOffset"]=24,
            ["Suggested"]=JsonSerializer.SerializeToNode(plan[..80]),["Data"]=new JsonObject { ["Pads"]=Rows(0,24) } }));
        Require(pads["NextOffset"]!.GetValue<int>()==24 && !pads.ContainsKey("Suggested"),"page suggestions would repeat");
    }

    public static void Safety()
    {
        EditStep Step(int i,string status) => new() { Key="s"+i,Action="place",Block="Metal block",Cell=[0,0,i],Status=status,
            Message="Checked the native placement and support for this step." };
        var steps=Enumerable.Range(0,96).Select(i=>Step(i,i==95?"unknown":"verified")).ToArray();
        var receipt=new EditReceipt { OperationId="op",ShipId="ship",Status="partial",Steps=steps,Total=200,Offset=40,
            Counts=new() { ["verified"]=199,["unknown"]=1 } };
        steps[94].CurrentStatus="unknown";
        var warned=new Reply { Ok=true,Receipt=receipt,EngineeringWarnings=["Low reserve"],
            Suggested=steps.Select(s=>new EditOp { Key=s.Key,Cell=s.Cell! }).ToArray() };
        foreach (string tool in new[]{"verify_edit","apply_edit"})
        {
            var result=Report(tool,JsonSerializer.SerializeToNode(warned)!);
            var reply=Read(result);
            var kept=reply["Receipt"]!["Steps"]!.AsArray();
            var summary=result.StructuredContent!.Value;
            Require(kept.Count is >0 and <90 && reply["Suggested"]!.AsArray().Count==kept.Count &&
                reply["NextOffset"]!.GetValue<int>()==40+kept.Count,"draft steps and suggestions lost alignment");
            Require(result.IsError==false && !summary.GetProperty("safeToReplay").GetBoolean() &&
                summary.GetProperty("nextAction").GetString()!.Contains("reconcile") &&
                summary.GetProperty("engineeringWarnings")[0].GetString()=="Low reserve" &&
                summary.GetProperty("counts").GetProperty("unknown").GetInt32()==1,"an omitted row hid uncertain work");
            Require(reply["Truncation"]!["NextAction"]!.GetValue<string>().Contains("Do not resubmit"),"trimming invited a replay");
        }
        var failed=Report("inspect_systems",new JsonObject { ["Ok"]=false,["Message"]="No",["Data"]=new JsonObject { ["Weapons"]=Rows(0,96) } });
        Require(failed.IsError==true && Read(failed)["Ok"]!.GetValue<bool>()==false,"trimming changed a failure");
    }

    public static void Lifetime()
    {
        long now=1000;
        var store=new SavedResults(()=>now);
        var first=store.Save("ship","move_assembly","Suggested",true,Rows(0,2));
        Require(store.Find("ship",first.Id)!=null && store.Find("copy",first.Id)==null && !store.Release("copy",first.Id),"ship scope");
        now+=SavedResults.Lifetime;
        Require(store.Find("ship",first.Id)==null && !store.Page("ship",first.Id,0,null,null,null).Ok,"expiry");
        var ids=Enumerable.Range(0,SavedResults.MaxEntries+1).Select(_=>store.Save("ship","x","Suggested",true,Rows(0,1)).Id).ToArray();
        Require(store.Find("ship",ids[0])==null && ids.Skip(1).All(id=>store.Find("ship",id)!=null),"oldest eviction");
        var large=new JsonArray(new string('z',5*1048576));
        var a=store.Save("ship","x","Data.X",false,large);
        var b=store.Save("ship","x","Data.X",false,large.DeepClone().AsArray());
        Require(store.Find("ship",a.Id)==null && store.Find("ship",b.Id)!=null,"byte cap");
        Require(!store.Page("ship",b.Id,5,null,null,null).Ok && !store.Page("ship",b.Id,0,null,"exceptions",null).Ok &&
            store.Page("ship",b.Id,0,1,null,null) is { Ok:true,NextOffset:null },"saved page inputs");

        var directory=Directory.CreateTempSubdirectory("ftdmcp-limit-");
        try
        {
            string path=Path.Combine(directory.FullName,"ftdmcp.json");
            File.WriteAllText(path,"{\"ResponseKiB\":64}");
            Require(LiveOptions.Load(path) is { ResponseKiB:64,Warning:null },"configured limit");
            File.WriteAllText(path,"{\"ResponseKiB\":4}");
            Require(LiveOptions.Load(path) is { ResponseKiB:32,Warning:not null },"invalid limit");
        }
        finally { directory.Delete(true); }
    }
}
