using System.Text.Json;
using System.Reflection;
using FtdMcp.Core;
using FtdMcp.Host;
using ModelContextProtocol.Protocol;

internal static class ClientReliabilityChecks
{
    public static JsonElement Report(Reply page) =>
        ClientContract.Report("verify_edit",new CallToolResult { Content=[
            new TextContentBlock { Text=JsonSerializer.Serialize(page) }] }).StructuredContent!.Value;

    public static void GuestResults()
    {
        var host=new EditReceipt { OperationId="guest-plan",ShipId="live",Status="partial",
            Steps=[new(){Key="a",Status="verified"},new(){Key="b",Status="unknown"},
                new(){Key="c",Status="cancelled"}] };
        var guest=LiveEdits.GuestPage(host,true,1);
        Require(guest.Total==3 && guest.Steps.Single().Key=="c" && guest.Offset==1 &&
            guest.Counts!["verified"]==1 && guest.Counts["unknown"]==1,"guest summary lost a status or ignored the offset");
        guest.Steps[0].Message="client copy";
        Require(host.Steps[2].Message=="" && LiveEdits.GuestPage(host,false,0).Steps.Length==3,
            "a poll changed the cached proposal");
        var report=Report(new Reply {Ok=true,Receipt=guest});
        Require(!report.GetProperty("safeToReplay").GetBoolean() && report.GetProperty("operationId").GetString()=="guest-plan" &&
            report.GetProperty("nextAction").GetString()!.Contains("reconcile"),"unknown work hidden by a partial result");
    }

    public static void Region(Assembly native,Assembly mod)
    {
        var fixture=native.GetType("RemovalFixture",true)!;
        var ship=fixture.GetMethod("Bridges")!.Invoke(null,null)!;
        var type=mod.GetType("FtdMcp.Mod.VesselInspector",true)!;
        var inspector=Activator.CreateInstance(type)!;
        var options=mod.GetType("FtdMcp.Core.LiveOptions",true)!.GetField("Current")!.GetValue(null)!;
        var size=options.GetType().GetProperty("PageSize")!;
        var prior=size.GetValue(options);
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var region=type.GetMethod("Region",flags)!;
        object Read(int offset,string? token=null)
        {
            var input=JsonSerializer.Deserialize(JsonSerializer.Serialize(new {
                ShipId="original", Min=new[]{0,0,0}, Max=new[]{2,1,0},Offset=offset,PageToken=token
            }),mod.GetType("FtdMcp.Core.Request",true)!)!;
            return region.Invoke(inspector,[ship,input])!;
        }
        static bool Ok(object reply)=>(bool)reply.GetType().GetProperty("Ok")!.GetValue(reply)!;
        try
        {
            size.SetValue(options,4);
            var first=Read(0);
            if (!Ok(first) || (int?)first.GetType().GetProperty("NextOffset")!.GetValue(first)!=4)
                throw new Exception("Configurable first region page.");
            var pages=(System.Collections.IEnumerable)type.GetField("regionPages",flags)!.GetValue(inspector)!;
            var firstPage=pages.Cast<object>().Single();
            var token=(string)firstPage.GetType().GetField("Token")!.GetValue(firstPage)!;
            if (!Ok(Read(4,token)) || Ok(Read(4,"unknown")))
                throw new Exception("Stable page did not bind to the original scan.");
            var last=fixture.GetMethod("At")!.Invoke(null,[ship,2,1])!;
            last.GetType().GetField("color")!.SetValue(last,6);
            if (Ok(Read(4,token))) throw new Exception("Changed page remained eligible.");
            last.GetType().GetField("color")!.SetValue(last,0);
            type.GetMethod("InvalidateRegionPages",flags)!.Invoke(inspector,null);
            if (Ok(Read(4,token))) throw new Exception("Discarded region token was reused.");
        }
        finally { size.SetValue(options,prior); }
    }

    private static void Require(bool value,string message)
    {
        if (!value) throw new Exception("Reliability test failed: "+message);
    }

    public static void Verify()
    {
        var directory=Directory.CreateTempSubdirectory("ftdmcp-queue-");
        var journal=new ReceiptStore(directory.FullName) { HistoryLimit=2 };
        try
        {
            var reopened=new ReceiptStore(directory.FullName);
            EditReceipt Step(string id,int count,string status)=>new()
            {
                OperationId=id, Status=status,
                Steps=[new EditStep { Status="verified", Sequence=count, Recovery="power corrected" },
                    new EditStep { Status=status=="pending"?"queued":"verified" }]
            };
            Require(journal.TryBegin("hot","original",out _),"fresh claim");
            journal.SaveProgress(Step("hot",0,"pending"));
            journal.Flush();
            journal.SaveProgress(Step("hot",1,"pending"));
            journal.Flush();
            Require(journal.Metrics is { DeltaWrites:1, PendingOperations:0, Writes:4, Bytes:>0 },
                "incremental receipt writes and metrics");
            var metadata=Step("hot",1,"pending");
            metadata.Steps[0].AvailableMaterials=12;
            metadata.Steps[0].Rotation=7;
            metadata.Steps[0].FootprintSize=4;
            journal.SaveProgress(metadata);
            journal.Flush();
            Require(reopened.Find("hot")?.Steps[0] is { AvailableMaterials:12, Rotation:7, FootprintSize:4 },
                "metadata-only changes lost on reconnect");
            for (int n=1;n<=100;n++) journal.SaveProgress(Step("hot",n,"pending"));
            Require(journal.Find("hot")?.Steps[0].Sequence==100,"read through coalescing queue");
            journal.Flush();
            using (var torn=new FileStream(directory.GetFiles("*.steps").Single().FullName,FileMode.Append))
                torn.Write([18,0,0,0,1,2,3]);
            var unfinished=reopened.Find("hot")!;
            Require(unfinished.Status=="unknown" && unfinished.Steps[0].Sequence==100 &&
                unfinished.Steps[1].Status=="unknown","restart must not resume a pending operation");
            Require(reopened.RecentRecoveryIds(2).Single()=="hot","reconnect to a partial recovery");
            for (int n=101;n<128;n++) journal.SaveProgress(Step("hot",n,"pending"));
            journal.Save(Step("hot",128,"verified"));
            journal.Flush();
            Require(reopened.Find("hot") is { Status:"verified", Steps:[{ Sequence:128, Recovery:"power corrected" },_] },
                "a stale asynchronous write replaced the terminal receipt");
            for (int i=0;i<4;i++)
            {
                var id="retire"+i;
                journal.TryBegin(id,id,out _);
                var ordinary=Step(id,i,"verified");
                ordinary.Steps[0].Recovery=null;
                journal.Save(ordinary);
            }
            Require(!journal.TryBegin("hot","original",out var prior) && prior?.Status=="verified","evicted claim replay");
            Require(journal.RecentIds(2).Length==2 && reopened.RecentIds(9).Contains("hot"),"bounded reconnect lookup");
            Require(directory.GetFiles("*.json").Length==5 && directory.GetFiles("*.steps").Length==0 &&
                directory.GetFiles("*.tmp").Length==0,"temporary receipt leaked");
            var reconnect=new ReceiptStore(directory.FullName){ HistoryLimit=2 };
            Require(reconnect.RecentRecoveryIds(2).Single()=="hot","ordinary receipts hid a recent recovery");
        }
        finally { journal.Flush(); directory.Delete(true); }

        var book=new ProposalBook<object>();
        var active=Guid.NewGuid();
        book.Add(active,new object(),"active");
        Guid first=default,last=default;
        for (int i=0;i<48;i++)
        {
            var ticket=Guid.NewGuid();
            first=i==0?ticket:first;
            last=ticket;
            book.Add(ticket,new object(),"guest"+i);
            book.Retire(ticket,8);
        }
        Require(book.Count==1 && book.TryGetValue(active,out _),"active guest proposal lost");
        Require(!book.TryGetValue(first,out _) && book.TryGetValue(last,out _) && book.WasIssued("guest0"),
            "bounded guest history and late poll");
        bool duplicate=false;
        try { book.Add(Guid.NewGuid(),new object(),"guest0"); } catch (ArgumentException) { duplicate=true; }
        Require(duplicate,"retired guest ID replay");

        var source=new Tool { Name="preview_edit",InputSchema=JsonSerializer.SerializeToElement(new
        {
            type="object",properties=new { shipId=new { type="string" }, cell=new { type="array" },
                operations=new { type="array", items=new { properties=new { rotation=new { type="integer" } } } } }
        }) };
        var fields=ClientContract.Describe(source).InputSchema.GetProperty("properties");
        Require(fields.GetProperty("cell").GetProperty("minItems").GetInt32()==3 &&
            fields.GetProperty("operations").GetProperty("items").GetProperty("properties").GetProperty("rotation")
                .GetProperty("maximum").GetInt32()==23 && fields.GetProperty("shipId").GetProperty("description").GetString()!.Length>0,
            "key schema guidance missing");
        Require(!source.InputSchema.GetProperty("properties").GetProperty("cell").TryGetProperty("minItems",out _),
            "schema mutation leaked between clients");
        var failed=ClientContract.Report("preview_edit",new CallToolResult {Content=[
            new TextContentBlock { Text="""{"Ok":false,"Message":"invalid"}""" }]});
        Require(failed.IsError==true && failed.StructuredContent!.Value.TryGetProperty("nextAction",out _)
            && ((TextContentBlock)failed.Content[0]).Text.Contains("invalid"),"MCP client missed rejection");
        Require(failed.StructuredContent!.Value.GetProperty("reply").GetProperty("Message").GetString()=="invalid",
            "structured rejection lost the original reply");
        const string listing="""{"Ok":true,"Ships":[{"ShipId":"live","Name":"Twin"}],"NextOffset":6,"Data":{"Rows":[1,2]}}""";
        var listed=ClientContract.Report("list_ships",new CallToolResult {Content=[new TextContentBlock { Text=listing }]});
        using (var original=JsonDocument.Parse(listing))
            Require(JsonElement.DeepEquals(listed.StructuredContent!.Value.GetProperty("reply"),original.RootElement) &&
                listed.StructuredContent!.Value.GetProperty("nextOffset").GetInt32()==6 &&
                ((TextContentBlock)listed.Content[0]).Text==listing,"structured-only client lost ship rows");
        var rejectedReview=ClientContract.Report("review_ship",new CallToolResult {Content=[
            new TextContentBlock { Text=JsonSerializer.Serialize(Reply.Fail("invalid limits")) }]});
        Require(rejectedReview.IsError==true,"rejection with null offset and cursor");
        var rejected=ClientContract.Report("inspect_construct",new CallToolResult {Content=[
            new TextContentBlock { Text="""{"Ok":true,"Protocol":6}""" }]});
        Require(!rejected.StructuredContent!.Value.GetProperty("compatibility").GetProperty("matched").GetBoolean(),
            "older companion mismatch");
        var preview=new Reply { Ok=true, Offer=new EditOffer
            { OperationId="approval", ShipId="ship", PreviewId="review", Description="3 steps, cap 100" } };
        Require(BuilderConsole.DescribeOffer(preview.Offer).Contains("approval"),"offer lacks stable plan ID");
        var bridge=new AmbiguousOffers();
        new BuilderConsole(bridge).Run("approve this ship",preview);
        Require(!bridge.Applied,"ambiguous approval");
    }
    private sealed class AmbiguousOffers : IBuilder
    {
        public bool Applied;
        public Reply Send(Request request)
        {
            Applied|=request.Action=="apply_edit";
            return new Reply { Ok=true };
        }
    }
}
