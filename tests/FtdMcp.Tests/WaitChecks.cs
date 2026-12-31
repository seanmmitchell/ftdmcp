using FtdMcp.Core;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text;
using System.Text.Json;

internal static class WaitChecks
{
    // Replay a 96-placement receipt on both transports, advancing 32 steps per observation.
    internal sealed class Bridge : IBuilder
    {
        private readonly Dictionary<string,int> reads=new();
        public Reply Send(Request request)
        {
            if (request.Action!="verify_edit" || request.Protocol!=LiveEdits.Protocol) throw new Exception("Unexpected write");
            string id=request.OperationId!;
            int n;
            lock (reads) n=reads[id]=reads.GetValueOrDefault(id)%3+1;
            string status=id switch
            {
                "serial" or "wait" => n==3?"verified":"pending",
                "review" => n==1?"preparing":"preview",
                "selective" => n==1?"pending":"partial",
                "mixed" or "busy" => "pending",
                _=>id
            };
            int done=id is "serial" or "wait"?32*n:0;
            var counts=new Dictionary<string,int> { ["verified"]=done,["queued"]=96-done };
            if (id=="mixed") { counts["unknown"]=1; counts["queued"]--; }
            if (id=="review")
                counts=new() { ["invalid"]=1,["waiting_materials"]=1,[n==1?"checking":"ready"]=94 };
            if (id=="selective")
                counts=new() { ["skipped"]=95,[n==1?"pending":"reversed"]=1 };
            return new Reply { Ok=true,Protocol=LiveEdits.Protocol,
                Receipt=new() { OperationId=id,OriginalId=id=="selective"?"source":null,
                    Status=status,Counts=counts,Total=96,Offset=request.Offset,
                    Steps=request.Summary?[]:[new EditStep { Key="beam-"+request.Offset,Status=status }] } };
        }
    }

    internal static async Task Sequence(McpClient client,CancellationToken ct)
    {
        async Task<(JsonElement Report,int Bytes)> Read(string id,int ms,bool summary=true)
        {
            var result=await client.CallToolAsync("verify_edit",new Dictionary<string,object?> {
                ["operationId"]=id,["waitMs"]=ms,["summary"]=summary,["offset"]=summary?0:16 },cancellationToken:ct);
            var text=((TextContentBlock)result.Content.Single()).Text!;
            using var doc=JsonDocument.Parse(text);
            var report=result.StructuredContent!.Value;
            if (report.GetProperty("operationId").GetString()!=id ||
                !summary && doc.RootElement.GetProperty("Receipt").GetProperty("Steps")[0].GetProperty("Key").GetString()!="beam-16")
                throw new Exception("Lost operation or page");
            return (report,Encoding.UTF8.GetByteCount(text));
        }
        foreach (string status in new[]{"verified","waiting_materials","partial","unknown","cancelled","mixed"})
        {
            var result=(await Read(status,1500)).Report;
            if (result.GetProperty("status").GetString()!=(status=="mixed"?"pending":status) ||
                result.TryGetProperty("waitExpired",out _)) throw new Exception("Missed blocker "+status);
        }
        foreach (int invalid in new[]{-1,30001})
        {
            var rejected=await client.CallToolAsync("verify_edit",new Dictionary<string,object?> {
                ["operationId"]="busy",["waitMs"]=invalid },cancellationToken:ct);
            if (rejected.IsError!=true) throw new Exception("Unbounded wait");
        }
        int bytes=0;
        for (int i=0;i<3;i++) bytes+=(await Read("serial",0)).Bytes;
        var waited=await Read("wait",2500);
        if (waited.Report.GetProperty("counts").GetProperty("verified").GetInt32()!=96 || waited.Bytes>=bytes)
            throw new Exception("Lost progress");
        Console.WriteLine($"96 simulated placements, immediate 3 calls / {bytes} text bytes, wait 1 call / {waited.Bytes} bytes.");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var abandoned=client.CallToolAsync("verify_edit",new Dictionary<string,object?> {
            ["operationId"]="busy",["waitMs"]=30000 },cancellationToken:cancel.Token);
        cancel.CancelAfter(150);
        try { await abandoned; throw new Exception("Ignored client cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) {}
        var undo=(await Read("selective",2000)).Report;
        if (undo.GetProperty("status").GetString()!="partial" ||
            undo.GetProperty("counts").GetProperty("reversed").GetInt32()!=1)
            throw new Exception("Rows outside a selective undo ended the wait before verification");
        var busy=Read("busy",900);
        if ((await Read("review",2000,false)).Report.GetProperty("status").GetString()!="preview" || busy.IsCompleted)
            throw new Exception("Wait blocked concurrent review");
        var expired=(await busy).Report;
        if (!expired.GetProperty("waitExpired").GetBoolean() || expired.GetProperty("counts").GetProperty("queued").GetInt32()!=96 ||
            (await Read("busy",0)).Report.GetProperty("status").GetString()!="pending") throw new Exception("Wait cancelled work");
    }
}
