using System.Reflection;
using System.Text.Json;
using FtdMcp.Core;
using FtdMcp.Host;
using ModelContextProtocol.Protocol;

internal static partial class SelectionChecks
{
    private static void Require(bool ok,string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static long BridgeBytes<T>(T value)
    {
        using var stream=new MemoryStream();
        Wire.Write(stream,value);
        stream.Position=0;
        Wire.Read<T>(stream);
        return stream.Length;
    }

    private static int McpBytes(string tool,Reply response)
    {
        var output=typeof(BuilderTools).GetMethod("Output",BindingFlags.Static|BindingFlags.NonPublic)!;
        var text=(string)output.Invoke(null,[response,null])!;
        var result=ClientContract.Report(tool,new CallToolResult { Content=[new TextContentBlock { Text=text }] });
        if (response.Display!=null)
            Require(result.StructuredContent!.Value.GetProperty("total").GetInt32()==response.Display.Total,"structured totals");
        return JsonSerializer.SerializeToUtf8Bytes(result,JsonSerializerOptions.Web).Length;
    }

    public static void Compare(string phase,Reply summary,Reply full)
    {
        long a=BridgeBytes(summary),b=BridgeBytes(full);
        int c=McpBytes("verify_edit",summary),d=McpBytes("verify_edit",full);
        Console.WriteLine($"{phase} response bytes, compact vs first detailed page, bridge {a}/{b}, MCP {c}/{d}");
        Require(a<b && c<d,phase+" summary size");
    }

    private sealed class FixturePort(Func<RemovalSelection,EditOp[]> plan) : ILivePort,IRemovalPlanner
    {
        public string Actor=>"builder";
        public string Name(string ship)=>ship;
        public string? Denied(string ship)=>null;
        public Reply Read(Request r)=>Reply.Success("fixture");
        public EditOp[] SelectRemovals(string ship,RemovalSelection r)=>plan(r);
        public EditStep Check(string ship,EditOp op,string key,ShipRequirements? requirements)=>new(){Status="ready",Reversible=true};
        public EditStep Submit(string ship,EditOp op,string key)=>throw new Exception("unexpected submit");
        public EditStep Verify(string ship,EditOp op,string key)=>throw new Exception("unexpected verify");
        public EditStep Undo(string ship,EditOp op,string key)=>throw new Exception("unexpected undo");
    }

    // A client that reconnects has only the ship and selection IDs. Use a new host for every
    // call and let the mod bind the same builder again, as it does for each live request.
    private static void Reconnected(Func<Request,Reply> read,string all,string reduced)
    {
        JsonElement Call(Func<BuilderTools,string> tool)
        {
            var reply=JsonSerializer.Deserialize<JsonElement>(tool(new BuilderTools(new MapClient(read))));
            Require(reply.GetProperty("Ok").GetBoolean(),"lost after reconnect. "+reply.GetProperty("Message").GetString());
            return reply;
        }
        string[] Members(string id,int count)
        {
            var cells=new List<string>();
            for (int? offset=0;offset!=null;)
            {
                var page=Call(c=>c.InspectSelection("ship",id,offset:offset.Value,detail:"full"));
                Require(page.GetProperty("Selection").GetProperty("SelectionId").GetString()==id &&
                    page.GetProperty("Selection").GetProperty("Count").GetInt32()==count,"a different set after reconnect");
                var rows=page.GetProperty("Data").GetProperty("Members").EnumerateArray().ToArray();
                Require(rows.Length>0 && rows[0].GetProperty("Key").GetInt32()==cells.Count,"page order changed after reconnect");
                cells.AddRange(rows.Select(m=>m.GetProperty("Cell").GetRawText()));
                offset=page.TryGetProperty("NextOffset",out var next) && next.ValueKind==JsonValueKind.Number?next.GetInt32():null;
            }
            Require(cells.Count==count && cells.Distinct().Count()==count,"members lost or repeated after reconnect");
            return cells.ToArray();
        }
        var original=Members(all,480);
        var kept=Members(reduced,462);
        Require(original.Intersect(kept).SequenceEqual(kept),"membership changed after reconnect");
        var removed=Call(c=>c.RefineSelection("ship",all,"subtract",otherSelectionId:reduced));
        Require(removed.GetProperty("Selection").GetProperty("Count").GetInt32()==18,"could not reuse both sets after reconnect");
    }

    internal static void Run(Assembly native,Assembly mod)
    {
        var fixture=native.GetType("RemovalFixture",true)!;
        var ship=fixture.GetMethod("Beams")!.Invoke(null,null)!;
        var type=mod.GetType("FtdMcp.Mod.VesselInspector",true)!;
        var inspector=Activator.CreateInstance(type)!;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object Native(object input,string name)=>JsonSerializer.Deserialize(JsonSerializer.Serialize(input,input.GetType()),
            mod.GetType("FtdMcp.Core."+name,true)!)!;
        Reply Read(Request r)
        {
            r.ShipId??="ship";
            var response=type.GetMethod("Read")!.Invoke(inspector,[ship,Native(r,"Request")])!;
            return JsonSerializer.Deserialize<Reply>(JsonSerializer.Serialize(response))!;
        }
        EditOp[] Plan(RemovalSelection input)
        {
            try
            {
                var selector=Native(input,input.GetType().Name);
                var steps=type.GetMethod("PlanSelection",flags)!.Invoke(inspector,[ship,"ship",null,selector])!;
                return JsonSerializer.Deserialize<EditOp[]>(JsonSerializer.Serialize(steps))!;
            }
            catch (TargetInvocationException e) when (e.InnerException is ArgumentException invalid)
            {
                throw new ArgumentException(invalid.Message,invalid);
            }
        }
        var engine=new LiveEdits(new FixturePort(Plan),new ReceiptStore(null));
        void Bind(string actor)=>type.GetMethod("BindSelections",flags)!.Invoke(inspector,[actor]);
        Bind("builder");
        bool Rejected(Request r)
        {
            try { return !Read(r).Ok; }
            catch (TargetInvocationException e) when (e.InnerException is ArgumentException) { return true; }
        }
        int calls=0;
        long bridge=0,mcp=0;
        void Count(Request r,object arguments,Reply reply)
        {
            calls++;
            bridge+=BridgeBytes(r)+BridgeBytes(reply);
            mcp+=JsonSerializer.SerializeToUtf8Bytes(new { name=r.Action,arguments },JsonSerializerOptions.Web).Length+McpBytes(r.Action,reply);
        }
        Request Region(string detail="auto")=>new(){Action="inspect_region",ShipId="ship",Min=[0,0,0],Max=[95,19,0],Detail=detail};
        Request Inspect(string id,string detail="summary")=>new() { Action="inspect_selection",SelectionId=id,Detail=detail };
        Request Refine(string id,SelectionFilter filter)=>new(){Action="refine_selection",SelectionId=id,Filter=filter,Plan="filter",Detail="auto"};
        Request Combine(string id,string other,string mode)=>new(){Action="refine_selection",SelectionId=id,
            OtherSelectionId=other,Plan=mode,Detail="summary"};
        Request Preview(ReplacementSelection replace,string id)=>new() {Action="preview_edit",Protocol=LiveEdits.Protocol,
            ShipId="ship",OperationId=id,Replace=replace,Detail="auto"};
        var page=Region("full");
        var cells=new List<int[]>();
        while (true)
        {
            var reply=Read(page);
            Require(reply.Ok,reply.Message);
            Count(page,new {page.ShipId,page.Min,page.Max,page.Detail,page.Offset,page.PageToken},reply);
            using var json=JsonDocument.Parse(reply.DataJson!);
            foreach (var block in json.RootElement.GetProperty("Blocks").EnumerateArray())
            {
                var p=block.GetProperty("Cell").Deserialize<int[]>()!;
                if (p[0] is >=8 and <=16 && p[1] is >=2 and <=4 || p[0] is >=56 and <=64 && p[1] is >=11 and <=13) continue;
                cells.Add(p);
            }
            if (reply.NextOffset==null) break;
            page.Offset=reply.NextOffset.Value;
            page.PageToken=json.RootElement.GetProperty("PageToken").GetString();
        }
        var baseline=Preview(new() { Cells=cells.ToArray(),WithBlock="Alloy Beam" },"baseline");
        var original=engine.Execute(baseline);
        Require(calls==20 && original.Receipt?.Total==462,"baseline "+original.Message);
        Count(baseline,new {baseline.ShipId,baseline.Replace},original);
        long baseMcp=mcp,baseBridge=bridge;
        bridge=mcp=calls=0;
        var search=Region();
        var all=Read(search);
        Count(search,new {search.ShipId,search.Min,search.Max},all);
        Require(all.Selection is { Count:480,OccupiedCells:1920 } && all.Selection.ByMaterial["metal"]==480,"all roots");
        string a=all.Selection!.SelectionId;
        var refine=Refine(a,new() { Material="metal",Structural=true,Rotation=0,MinimumHealthPercent=90,
            Exclude=[new(){Min=[11,2,0],Max=[16,4,0]},new(){Min=[59,11,0],Max=[64,13,0]}] });
        var reduced=Read(refine);
        Count(refine,new {refine.ShipId,refine.SelectionId,refine.Filter},reduced);
        Require(reduced.Selection is { Count:462,OccupiedCells:1848 },"whole footprint exclusions");
        string b=reduced.Selection!.SelectionId;
        var inspect=Inspect(b);
        var summary=Read(inspect);
        Count(inspect,new {inspect.ShipId,inspect.SelectionId,inspect.Detail},summary);
        var preview=Preview(new() {SelectionId=b,WithBlock="Alloy Beam"},"selected");
        var frozen=engine.Execute(preview);
        Require(frozen.Receipt?.Total==462 && frozen.Display?.DetailUsed=="summary","compact preview "+frozen.Message);
        Count(preview,new {preview.ShipId,preview.Replace},frozen);
        Console.WriteLine($"480 beams through preview, calls 21/{calls}, bridge bytes {baseBridge}/{bridge}, MCP bytes {baseMcp}/{mcp}");
        Require(calls==4 && mcp*10<=baseMcp && bridge*10<=baseBridge,"selection transfer reduction");
        Require(JsonSerializer.Serialize(Plan(baseline.Replace!))==JsonSerializer.Serialize(Plan(preview.Replace!)),
            "different target identity, order or rotation");
        Require(Read(Inspect(a)).Selection!.Count==480 && Read(Combine(a,b,"union")).Selection!.Count==480 &&
            Read(Combine(a,b,"intersection")).Selection!.Count==462 && Read(Combine(a,b,"subtract")).Selection!.Count==18,"set operations");
        var sample=Inspect(b,"full");
        sample.Sample=3;
        Require(Read(sample).Display?.Returned==3 && Read(sample).DataJson==Read(sample).DataJson,"deterministic sample");
        Reconnected(r=> { Bind("builder"); return Read(r); },a,b);
        var single=Region("summary");
        single.Max=[3,0,0];
        Require(Read(single).Selection?.Count==1,"single");
        single.Detail="auto";
        single.Revision="unknown";
        Require(Rejected(single),"unknown revision silently widened a small delta to a full search");
        single.Detail="summary";
        single.Revision=null;
        single.Query="absent";
        Require(Read(single).Selection?.Count==0,"empty");
        var clipped=Region("summary");
        clipped.Max=[2,0,0];
        Require(Read(clipped).Display!.Reasons["incomplete_footprint"]==1,"incomplete footprint");
        var child=Region("summary");
        child.Grid="42";
        var childSet=Read(child).Selection!;
        Require(childSet.Grid=="42" && childSet.Count==1 && Rejected(Combine(a,childSet.SelectionId,"union")),"child scope");
        var protectedSet=Inspect(a);
        protectedSet.Brief=new DesignBrief {ClearCells=[[2,0,0]]};
        Require(Read(protectedSet).Display!.Reasons["protection_changed"]==1,"protected occupied cell");
        var wrong=Inspect(a);
        wrong.ShipId="other";
        Require(Rejected(wrong),"wrong ship");
        fixture.GetMethod("Substitute")!.Invoke(null,[ship]);
        Require(Read(Inspect(b,"exceptions")).Selection?.Stale==1,"identical replacement");
        var overlay=Read(new Request { Action="inspect_geometry",SelectionId=b,Min=[0,0,0],Max=[7,0,0],
            GeometryImage=true,Plan="plan" });
        using var geometry=JsonDocument.Parse(overlay.DataJson!);
        var mask=geometry.RootElement.GetProperty("Selection");
        Require(mask.GetProperty("Clipped").GetInt32()==460 && mask.GetProperty("Rows")[0].GetString()=="!!!!****",
            "geometry overlay stale or clipped");
        Require(!engine.Execute(Preview(preview.Replace!,"changed")).Ok,"replaced target accepted");
        Require(Read(Refine(b,new() {ValidOnly=true})).Selection?.Count==461,"valid subset");
        var updated=Read(Region("summary")).Selection!;
        Require(Rejected(Combine(a,updated.SelectionId,"union")),"conflicting member versions");
        var originalBlock=fixture.GetMethod("At")!.Invoke(null,[ship,4,0])!;
        originalBlock.GetType().GetField("color")!.SetValue(originalBlock,1);
        Require(Read(Inspect(b)).Selection is { Stale:1, Changed:1, Count:462 },"state change vs stale identity");
        Request Release(string id)=>new() {Action="release_selection",SelectionId=id};
        Require(Read(Release(a)).Ok && Rejected(Inspect(a)) && Read(Inspect(b)).Ok,"release");
        Require(Read(Release(b)).Ok && engine.Execute(preview).PreviewId==frozen.PreviewId,"frozen retry re-selected");
        string Fresh()=>Read(Region("summary")).Selection!.SelectionId;
        var old=Fresh();
        var cache=(System.Collections.IList)type.GetField("selections",flags)!.GetValue(inspector)!;
        var expiring=cache[cache.Count-1]!;
        expiring.GetType().GetField("Expires")!.SetValue(expiring,0L);
        Require(Rejected(Inspect(old)),"expired selection");
        old=Fresh();
        for (int i=0;i<24;i++) Fresh();
        Require(Rejected(Inspect(old)),"bounded selection cache");
        old=Fresh();
        Bind("new builder");
        Require(Rejected(Inspect(old)),"wrong actor");
        old=Fresh();
        type.GetMethod("Reset")!.Invoke(inspector,null);
        Require(Rejected(Inspect(old)),"reset");
        dynamic named=fixture.GetMethod("At")!.Invoke(null,[ship,8,0])!;
        named.IdSet.Name.Us="Named beam";
        var snapshot=Read(new Request {Action="restore_design",Plan="capture",ConfirmSnapshot=true});
        using var design=JsonDocument.Parse(snapshot.DataJson!);
        var live=Region("summary");
        live.Min=[4,0,0];
        live.Max=[7,0,0];
        var beforeDamage=Read(live).Selection!.SelectionId;
        fixture.GetMethod("Damage")!.Invoke(null,[ship]);
        var damage=Read(new Request {Action="inspect_damage",Detail="summary",Grid="main",
            SnapshotId=design.RootElement.GetProperty("SnapshotId").GetString()});
        Require(damage.Selection is { Count:3,Kind:"mixed" } && damage.Selection.ByKind["destroyed"]==1 &&
            damage.Selection.ByKind["missing"]==1 && damage.Selection.ByKind["blockRoot"]==1,"typed damage "+JsonSerializer.Serialize(damage.Selection));
        Require(Read(Refine(damage.Selection!.SelectionId,new(){Kind="blockRoot"})).Selection?.Count==1,"damage kind");
        var missing=Read(Refine(damage.Selection.SelectionId,new(){Kind="missing"})).Selection!;
        Require(missing.ByMaterial.GetValueOrDefault("metal")==1 &&
            Read(Refine(missing.SelectionId,new(){Material="metal",Structural=true})).Selection?.Count==1 &&
            Read(Refine(missing.SelectionId,new(){Material="alloy"})).Selection?.Count==0,
            "missing named beam lost its structural type or material");
        var repair=Read(new Request {Action="restore_design",Plan="plan",
            SnapshotId=design.RootElement.GetProperty("SnapshotId").GetString()});
        Require(repair.Ok && repair.Suggested?.Length is null or 0,"named beam allowed for automatic restoration");
        var destroyed=Read(Refine(damage.Selection.SelectionId,new(){Kind="destroyed"})).Selection!.SelectionId;
        foreach (var mode in new[] { "union","intersection","subtract" })
            Require(Rejected(Combine(beforeDamage,destroyed,mode)),"same root counted as both destroyed and live for "+mode);
        Require(!engine.Execute(Preview(new(){SelectionId=damage.Selection.SelectionId,WithBlock="Alloy Beam"},"loss")).Ok,
            "missing targets allowed");
    }
}
