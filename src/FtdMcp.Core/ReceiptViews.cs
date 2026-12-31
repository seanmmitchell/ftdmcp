using System.Runtime.Serialization.Json;

namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
    // Always count from the original receipt. Only detached result rows travel to the caller.
    private static bool LargeReceipt(EditReceipt receipt,int limit,EditOp[]? suggested)
    {
        if (receipt.Steps.Length>Math.Min(limit,LiveOptions.Current.PageSize)) return true;
        // Bound work even for a still-preparing plan. Never serialize a large list to decide
        // whether to send one page. Suggested configuration strings may dominate a small page.
        using var buffer=new MemoryStream();
        new DataContractJsonSerializer(typeof(EditReceipt)).WriteObject(buffer,receipt);
        if (suggested!=null && buffer.Length<=ResultView.InlineBytes)
            new DataContractJsonSerializer(typeof(EditOp[])).WriteObject(buffer,suggested);
        return buffer.Length>ResultView.InlineBytes;
    }

    private static string Reason(EditStep row)
    {
        string code=row.Message switch
        {
            var m when m.IndexOf("prerequisite",StringComparison.OrdinalIgnoreCase)>=0 => "prerequisite",
            var m when m.IndexOf("connectivity",StringComparison.OrdinalIgnoreCase)>=0 ||
                m.Contains("stay connected") => "connectivity",
            var m when m.Contains("changed") || m.Contains("revision") => "changed_target",
            var m when m.Contains("cap") || m.Contains("budget") => "budget",
            var m when m.Contains("timed out") => "timeout",
            var m when m.Contains("Occupied") || m.Contains("overlaps") => "occupied",
            var m when m.Contains("safe reversal") => "irreversible",
            _ => "other"
        };
        return row.Status+"/"+code;
    }

    public static Reply GuestView(EditReceipt receipt,Request r) => Present(receipt,r,null,16,null);

    private static Reply Present(EditReceipt receipt,Request request,string? preview,int limit,EditOp[]? suggested)
    {
        var mode=request.Detail!;
        if (mode=="auto") mode=LargeReceipt(receipt,limit,suggested)?"summary":"full";
        bool compact=mode=="summary";
        bool exceptions=mode=="exceptions";
        int offset=request.Offset;
        if (compact && offset!=0) return Reply.Fail("Page using detail=full or exceptions.");
        string? revision=null;
        if (exceptions)
        {
            revision=ResultView.PageRevision(receipt.Steps.Where(s=>ExceptionStatus(s.Status))
                .Select(s=>s.Key+"|"+s.Status+"|"+s.Message).Prepend(receipt.OperationId));
            if (request.ViewRevision!=null && request.ViewRevision!=revision)
                return Reply.Fail("Exception list changed. Restart at offset 0 without viewRevision.");
        }
        int take=compact?3:Math.Min(LiveOptions.Current.PageSize,limit);
        var snapshot=Snapshot(receipt,compact || exceptions,offset,take);
        if (compact)
            foreach (var sample in snapshot.Steps)
            {
                if (sample.Message.Length>256) sample.Message=sample.Message.Substring(0,256)+"…";
                if (sample.Recovery?.Length>256) sample.Recovery=sample.Recovery.Substring(0,256)+"…";
            }
        var view=new ResultView { DetailUsed=mode,Total=snapshot.Total,Returned=snapshot.Steps.Length,
            ReadTool=request.PreviewOnly?"undo_edit":"verify_edit",ViewRevision=revision,
            Actions=new(),Cost=0,Reversible=0,Irreversible=0 };
        foreach (var row in receipt.Steps)
        {
            var action=row.Action??"unspecified";
            view.Actions.TryGetValue(action,out int actions);
            view.Actions[action]=actions+1;
            view.Cost+=row.Cost;
            if (row.Reversible) view.Reversible++;
            else if (row.Status is not ("checking" or "deferred" or "queued")) view.Irreversible++;
            if (!ExceptionStatus(row.Status)) continue;
            view.ExceptionTotal++;
            var key=Reason(row);
            view.Reasons.TryGetValue(key,out int count);
            view.Reasons[key]=count+1;
        }
        int length=exceptions?view.ExceptionTotal:view.Total;
        var result=new Reply { Ok=true,Receipt=snapshot,PreviewId=preview,Display=view,
            Message=receipt.Status+" | "+string.Join(", ",snapshot.Counts!.Select(p=>p.Value+" "+p.Key)) };
        if (!compact && offset+view.Returned<length) result.NextOffset=offset+view.Returned;
        if (compact && view.DetailsOmitted)
            result.Message+=". Use "+view.ReadTool+" with detail=full or exceptions for rows.";
        if (receipt.Status=="unknown" || snapshot.Counts!.ContainsKey("unknown"))
            result.Message+=" Uncertain outcome. Reconcile the original operation. Never replay.";
        if (snapshot.Recoveries>0) result.Message+=" Check edit_status for recoveries.";
        return result;
    }
}
