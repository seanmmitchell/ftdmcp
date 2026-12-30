namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
    private Batch PrepareUndo(Request r,string opId,string ship)
    {
        if (drafts.ContainsKey(opId) || queue.Any(b=>b.Ship==ship))
            throw new ArgumentException("Wait for submitted work to settle and cancel waiting work before undo.");
        var ids=new[]{Id(r.OriginalId)}.Concat(r.OriginalIds??Array.Empty<string>()).Distinct().ToArray();
        var sources=ids.Select(id=>jobs.TryGetValue(Id(id),out var b) && b.Ship==ship &&
            b.Receipt.OriginalId==null && b.Receipt.Actor==actor && b.Requester==null && !b.Receipt.Steps.Any(Waiting)
            ? b : throw new ArgumentException("Undo requires retained completed original edits on the same approved ship.")).ToArray();
        var keys=r.StepKeys==null ? null : new HashSet<string>(r.StepKeys);
        var rows=sources.SelectMany(b=>b.Order.Select(i=>(b,i,step:b.Receipt.Steps[i])))
            .OrderByDescending(x=>x.step.Sequence).ToArray();
        string Label(Batch source,int i)=>sources.Length==1?source.Ops[i].Key:source.StepId(i);
        if (keys!=null && (keys.Count==0 || keys.Except(rows.Select(x=>Label(x.b,x.i))).Any()))
            throw new ArgumentException("Select existing step keys. For several plans use operationId/stepKey.");
        // A retained dependency or a shared native undo can force additional members to stay.
        // Walk the closure once, including dependencies of newly retained group members.
        var blocked=new string?[rows.Length];
        var retained=new Queue<int>();
        var indices=Enumerable.Range(0,rows.Length).ToDictionary(i=>rows[i].b.StepId(rows[i].i));
        var groups=Enumerable.Range(0,rows.Length).Where(i=>rows[i].step.Group!=null)
            .ToLookup(i=>rows[i].step.Group!);
        var visited=new HashSet<string>();
        void Retain(int i,string reason)
        {
            if (blocked[i]!=null) return;
            blocked[i]=reason;
            retained.Enqueue(i);
        }
        for(int i=0;i<rows.Length;i++)
        {
            var (source,n,step)=rows[i];
            if (source.ReversedKeys.Contains(step.Key)) Retain(i,"Already reversed.");
            else if (step.Status!="verified" || r.TuningOnly && source.Ops[n].Action!="configure" ||
                keys!=null && !keys.Contains(Label(source,n))) Retain(i,"Outside the selected verified changes.");
            else if (!step.Reversible) Retain(i,"No safe reversal recorded.");
        }
        while (retained.Count>0)
        {
            var (source,n,step)=rows[retained.Dequeue()];
            if (source.ReversedKeys.Contains(step.Key)) continue;
            if (step.Group!=null && visited.Add(step.Group))
                foreach (int member in groups[step.Group]) Retain(member,"Would also undo a retained group member.");
            if (step.Status is "verified" or "unknown" or "partial")
                foreach (var dep in source.Ops[n].DependsOn)
                    if (indices.TryGetValue(source.Id+"/"+dep,out int parent))
                        Retain(parent,"A retained dependent still needs this change.");
        }
        var undo=new Batch { Ops=rows.Select(row=>row.b.Ops[row.i].Copy()).ToArray(),
            UndoDependents=new List<int>?[rows.Length],
            Order=Enumerable.Range(0,rows.Length).ToArray(), OriginalKeys=rows.Select(row=>row.b.StepId(row.i)).ToArray(),
            Receipt=new EditReceipt { OperationId=opId,OriginalId=ids[0],ShipId=ship,Actor=actor,Steps=new EditStep[rows.Length] } };
        for (int j=0;j<rows.Length;j++)
        {
            var (source,n,step)=rows[j];
            string? why=blocked[j];
            if (why==null)
                foreach (var dep in source.Ops[n].DependsOn)
                    if (indices.TryGetValue(source.Id+"/"+dep,out int parent))
                        (undo.UndoDependents[parent]??=new List<int>()).Add(j);
            var s=WithKey(new EditStep { Status=why==null?"queued":"skipped",Group=step.Group,
                Reversible=step.Reversible,Message=why??"Recheck native history and current block before undo." },undo.Ops[j]);
            s.Key=Label(source,n);
            undo.Ops[j].Key=s.Key;
            undo.Receipt.Steps[j]=s;
        }
        // Retirable pins every source during execution, and only one undo can run
        // per ship. Its workspace is already charged to those source plans.
        return undo;
    }

    private void FinishUndo(Batch undo,bool saved)
    {
        // A separate live readback cache is optional once the receipt is durable.
        // Keep the original available for later selective reversals either way.
        long size=undo.Ops.Sum(CostOf)/4;
        if (saved && size>Remaining().free) Release(undo);
        else undo.Allocation=size;
    }

    private void RecordReversal(Batch undo,int i,EditStep step)
    {
        if (step.Status!="reversed" || undo.OriginalKeys==null) return;
        var key=undo.OriginalKeys[i];
        int split=key.LastIndexOf('/');
        if (split>0 && jobs.TryGetValue(key.Substring(0,split),out var source))
            source.ReversedKeys.Add(key.Substring(split+1));
    }
}
