using System.Diagnostics;

namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
    // Validate all footprints against the same starting grid. A later placement
    // must already have support without relying on an unverified earlier write.
    private bool DispatchIndependent(Batch b,int pos,double spent,long now,Stopwatch timer,int budgetMs,
        IIndependentEditPort independent)
    {
        var steps=b.Receipt.Steps;
        var first=b.Order[pos];
        var head=b.Ops[first];
        if (pos+1>=b.Order.Length || head.DependsOn.Length!=0 || head.Action=="configure" && !b.Approved)
            return false;
        var occupied=new HashSet<(int,int,int)>();
        var candidates=new List<(int Index,EditStep Check)>();
        double cost=0,available=double.PositiveInfinity;
        // Leave room for dispatch. The normal serial path still makes progress
        // if one check alone consumes the budget.
        for (int p=pos;p<b.Order.Length && candidates.Count<targetGroup;p++)
        {
            if (timer.Elapsed.TotalMilliseconds>=budgetMs*.5) break;
            int n=b.Order[p];
            var op=b.Ops[n];
            if ((n!=first && !Unsent(steps[n])) || op.Action!=head.Action || op.Grid!=head.Grid ||
                op.DependsOn.Length!=0 || op.AttachTo!=null || op.Grid?.StartsWith("@",StringComparison.Ordinal)==true ||
                op.Action=="configure" && string.IsNullOrEmpty(op.ExpectedBlock) ||
                op.Action=="place" && op.Settings?.Count>0) break;
            var check=n==first?steps[n]:Check(b,n);
            if (check.Status!="ready" || !check.Reversible || check.Cells.Length==0 ||
                !independent.CanBatch(op,check)) break;
            cost+=check.Cost;
            available=Math.Min(available,check.AvailableMaterials??double.PositiveInfinity);
            if (spent+cost>b.Budget || cost>available ||
                check.Cells.Any(c=>c.Length!=3 || !occupied.Add((c[0],c[1],c[2])))) break;
            candidates.Add((n,check));
        }
        if (candidates.Count<2) return false;

        // Each root keeps its own durable step ID, verification and undo owner.
        // Only attempted writes leave the queue, even on a mid-dispatch timeout.
        var indices=new List<int>();
        var results=new List<EditStep>();
        foreach (var (n,planned) in candidates)
        {
            if (n!=first)
            {
                if (timer.ElapsedMilliseconds>=budgetMs || b.Cancelled || !grants.Contains(b.Ship) ||
                    port.Denied(b.Ship)!=null) break;
                var current=Check(b,n);
                if (current.Status!="ready" || !current.Reversible || current.Cost!=planned.Cost ||
                    !independent.CanBatch(b.Ops[n],current) || current.AvailableMaterials<current.Cost ||
                    current.Rotation!=planned.Rotation ||
                    current.Cells.Length!=planned.Cells.Length ||
                    current.Cells.Where((cell,i)=>!cell.SequenceEqual(planned.Cells[i])).Any() ||
                    timer.ElapsedMilliseconds>=budgetMs) break;
                steps[n]=current;
            }
            Set(steps[n],"submitted","Awaiting host confirmation.");
            EditStep result;
            try { result=port.Submit(b.Ship,b.Ops[n],b.StepId(n)); }
            catch (Exception error)
            {
                result=new EditStep { Status="unknown", Message="Interrupted dispatch. Inspect before retrying. "+error.Message };
            }
            indices.Add(n);
            results.Add(result);
            if (result.Status!="pending") break;
        }
        b.ScanAt=pos+indices.Count;
        Accept(b,indices.ToArray(),results.ToArray(),now);
        return true;
    }
}
