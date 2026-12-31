namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
    private sealed class Upload
    {
        internal string Ship="",Header="";
        internal int Count,Steps;
        internal long Allocation,PlanBytes,Touched;
        internal readonly List<EditOp[]> Chunks=new();
        internal readonly List<string> Hashes=new();
    }
    private readonly Dictionary<string,Upload> uploads=new();
    private int targetGroup=Math.Min(8,LiveOptions.Current.MaxGroup);
    private long serial;
    // Microseconds since Unix epoch also round-trip as a JS safe integer.
    private long Stamp()=>serial=Math.Max((DateTime.UtcNow.Ticks-621355968000000000L)/10,serial+1);
    public bool HasSessionApproval(string ship)=>grants.Contains(ship);
    public bool IsIdleAndApproved(string ship)=>grants.Contains(ship) &&
        !drafts.Values.Any(x=>x.Ship==ship) && !queue.Any(x=>x.Ship==ship) &&
        !uploads.Values.Any(x=>x.Ship==ship);
    private static T? Detach<T>(T? value) where T:class
    {
        if (value==null) return null;
        using var buffer=new MemoryStream();
        Wire.Write(buffer,value);
        buffer.Position=0;
        return Wire.Read<T>(buffer);
    }

    // Each original reserves room for review, progress, native history and one
    // active reversal. A quarter of the estimate is the reusable undo workspace.
    private const int BaseBytes=12*1024;
    private static long CostOf(EditOp op)
    {
        if (op==null) throw new ArgumentException("Missing edit step.");
        long chars=(op.Block?.Length??0)+(op.Grid?.Length??0)+(op.Key?.Length??0);
        if (op.Settings!=null) foreach (var p in op.Settings) chars+=p.Key.Length+(p.Value?.Length??0)+64;
        if (op.DependsOn!=null) foreach (var d in op.DependsOn) chars+=(d?.Length??0)+32;
        return BaseBytes+8*chars;
    }
    private (long free,string reason) Remaining()
    {
        var (bytes,reason)=PlanResources.Measure();
        var held=drafts.Values.Concat(jobs.Values).Sum(b=>b.Allocation)+uploads.Values.Sum(x=>x.Allocation);
        return (bytes-held,reason+(held>0?" less active plans and undo history":""));
    }
    // Select possible retirements without changing native undo or retained receipts.
    private List<Batch> Retirements(long size,int count,long staged=0)
    {
        var room=Remaining();
        long available=room.free+staged;
        var retire=new List<Batch>();
        if (size<=available) return retire;
        foreach (var old in Retirable().OrderBy(x=>x.LastUse))
        {
            retire.Add(old);
            available+=old.Allocation;
            if (size<=available) return retire;
        }
        throw new ArgumentException("Plan too large for "+room.reason+
            ". Estimated capacity "+(Math.Max(0,available)/(size/count))+" steps of this complexity. Reduce the selection or finish pending work.");
    }

    // Multipart previews only. No unreviewed command may be executed during upload.
    private Reply? Stage(Request r)
    {
        if (r.Action!="preview_edit" || string.IsNullOrWhiteSpace(r.ShipId) || r.RequestHost || r.Requester!=null ||
            r.Remove!=null || r.Operations is not {Length:>=1 and <=256} || r.Part is not int index ||
            r.Parts is not int count || count<1 || index<0 || index>=count)
            throw new ArgumentException("Use a local preview with shipId, stable operationId, 1–256 operations, zero-based part and total parts.");
        var id=Id(r.OperationId);
        if (jobs.ContainsKey(id) || (drafts.ContainsKey(id) && !drafts[id].Chunks.Any()) || journal.Find(id)!=null)
            throw new ArgumentException("Operation already claimed. Use verify_edit.");
        var chunk=r.Operations;
        var hash=Fingerprint(r);
        r.Operations=null;
        var header=Fingerprint(r);
        r.Operations=chunk;
        if (drafts.TryGetValue(id,out var frozen))
        {
            if (count!=frozen.Chunks.Count || frozen.Chunks[index]!=hash) throw new ArgumentException("Changed part. Use a fresh plan ID.");
            // Each matching part is review activity, including retries spanning the idle deadline.
            frozen.PreviewTouched=Now();
            // A companion retry must compare every chunk before returning the frozen preview.
            if (index+1<count) return AcknowledgePart(id,frozen.Ship,index+1,count);
            return PreviewSummary(frozen,request:r);
        }
        if (!uploads.TryGetValue(id,out var u))
        {
            if (index!=0) throw new ArgumentException("Stage part 0 first.");
            if (uploads.Count>=32) throw new ArgumentException("Finish or cancel an outstanding upload first.");
            u=new Upload { Ship=r.ShipId!,Header=header,Count=count };
        }
        if (u.Header!=header || u.Count!=count || index>u.Chunks.Count)
            throw new ArgumentException("Keep the same ship, limits and plan. Send all parts in order.");
        if (index==u.Chunks.Count)
        {
            var size=chunk.Sum(CostOf);
            // Until the last part arrives we retain only input copies. Charge 1 KiB per
            // operation plus the variable payload, without evicting any history.
            long storage=size-(BaseBytes-1024L)*chunk.Length;
            if (index+1<count && storage>Remaining().free)
                throw new ArgumentException("Insufficient space to stage this upload. Finish or cancel pending plans first.");
            Retirements(u.PlanBytes+size,u.Steps+chunk.Length,u.Allocation);
            u.Chunks.Add(CopyOperations(chunk));
            u.Hashes.Add(hash);
            u.Steps+=chunk.Length;
            u.PlanBytes+=size;
            u.Allocation+=storage;
            uploads[id]=u;
        }
        else if (u.Hashes[index]!=hash) throw new ArgumentException("Changed part. Cancel the upload or use another ID.");
        u.Touched=Environment.TickCount;
        if (u.Chunks.Count!=count) return AcknowledgePart(id,u.Ship,index+1,count);
        uploads.Remove(id);
        r.Operations=u.Chunks.SelectMany(c=>c).ToArray();
        stagedHashes=u.Hashes;
        return null;
    }
    private List<string>? stagedHashes;

    // An acknowledgement confirms the requested part, including retries. Only a
    // verify_edit poll reports the actual high water mark of an interrupted upload.
    private Reply AcknowledgePart(string id,string ship,int staged,int count) => new() {
        Ok=true, Staged=staged, Parts=count,
        Receipt=new EditReceipt { OperationId=id,ShipId=ship,Actor=actor,Status="uploading" },
        Message=$"Confirmed {staged}/{count} parts under {id}. Next zero-based part is {staged}." };

    private IEnumerable<Batch> Retirable() =>
        jobs.Values.Where(x=>!queue.Contains(x) && !queue.Any(b=>b.OriginalKeys!=null &&
            b.OriginalKeys.Any(k=>k.StartsWith(x.Id+"/",StringComparison.Ordinal))));

    private void Release(Batch old)
    {
        if (old.Receipt.OriginalId==null && port is IHistoryPort history)
            history.Release(Enumerable.Range(0,old.Ops.Length).Select(old.StepId).ToArray());
        jobs.Remove(old.Id);
    }

    private void Retire()
    {
        var old=Retirable().OrderBy(x=>x.LastUse).FirstOrDefault();
        if (old!=null) Release(old);
    }

    private Reply Status(Request r)
    {
        var room=Remaining();
        var reply=Reply.Success("Capacity estimates simple steps. Complex settings and dependencies reduce it. Use verify_edit with the plan ID for full results.");
        reply.Options=Detach(LiveOptions.Current);
        reply.Capacity=(int)(Math.Max(0,room.free)/BaseBytes);
        reply.LimitReason=room.reason;
        reply.Journal=journal.Metrics;
        reply.GroupSize=targetGroup;
        // Keep the per-client watermark in the result. Reads never acknowledge other clients' events.
        var events=new List<RecoveryReport>();
        var ids=jobs.Keys.Concat(journal.RecentRecoveryIds(LiveOptions.Current.HistoryLimit)).Distinct();
        foreach (var id in ids)
        {
            var receipt=jobs.TryGetValue(id,out var job)?job.Receipt:journal.Find(id);
            if (receipt==null || (r.ShipId!=null && receipt.ShipId!=r.ShipId) || receipt.Actor!=actor) continue;
            foreach (var step in receipt.Steps)
                if (step.ReportCursor>r.Since && step.Recovery!=null)
                    events.Add(new RecoveryReport { Cursor=step.ReportCursor.Value,OperationId=id,ShipId=receipt.ShipId,
                        Step=step.Key,Status=step.Status,Details=step.Recovery,Cell=step.Cell?.ToArray(),Grid=step.Grid });
        }
        reply.Reports=events.OrderBy(x=>x.Cursor).Take(LiveOptions.Current.PageSize).ToArray();
        reply.Cursor=reply.Reports.LastOrDefault()?.Cursor??r.Since;
        return reply;
    }

    private static int[] Order(Batch b)
    {
        // Iterative postorder handles deep cross-part chains without consuming the game thread's call stack.
        var ops=b.Ops;
        var steps=b.Receipt.Steps;
        var result=new List<int>();
        var marks=new byte[ops.Length];
        var stack=new Stack<(int index,int next)>();
        foreach (int root in Enumerable.Range(0,ops.Length).OrderByDescending(i=>ops[i].Priority)
            .ThenByDescending(i=>Essential(ops[i])))
        {
            if (marks[root]!=0) continue;
            stack.Push((root,0));
            while(stack.Count>0)
            {
                var (i,n)=stack.Pop();
                marks[i]=1;
                var deps=ops[i].DependsOn;
                if (steps[i].Status!="skipped" && n<deps.Length)
                {
                    if (!b.Index.TryGetValue(deps[n],out int j) || marks[j]==1 || steps[j].Status=="skipped")
                        Set(steps[i],"skipped","Missing, invalid or cyclic dependency: "+deps[n]);
                    else
                    {
                        stack.Push((i,marks[j]==2?n+1:n));
                        if (marks[j]==0) stack.Push((j,0));
                        continue;
                    }
                }
                marks[i]=2;
                result.Add(i);
            }
        }
        return result.ToArray();
    }
}
