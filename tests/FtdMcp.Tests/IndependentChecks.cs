using FtdMcp.Core;

internal static partial class PlanChecks
{
    public static void IndependentDispatch()
    {
        var options=LiveOptions.Current;
        var prior=(options.MaxGroup,options.AdaptiveBudget);
        try
        {
            options.AdaptiveBudget=false;
            (LiveEdits Engine,TestPort Port) Start(int limit,int count=96,string action="place",
                double? budget=null,Action<EditOp[]>? revise=null)
            {
                options.MaxGroup=limit;
                var port=new TestPort { Independent=true };
                var engine=new LiveEdits(port,new ReceiptStore(null));
                var request=R("preview_edit","batch");
                request.Operations=Enumerable.Range(0,count).Select(i=>new EditOp { Key="k"+i,
                    Action=action,Cell=[0,0,i],Block="Alloy",
                    Settings=action=="configure"?new() { ["name"]="part"+i }:null }).ToArray();
                revise?.Invoke(request.Operations);
                request.Budget=budget;
                Apply(engine,engine.Execute(request));
                return (engine,port);
            }
            Reply Finish(LiveEdits engine,string id="batch")
            {
                var poll=R("verify_edit",id);
                for(int i=0;i<110;i++)
                {
                    engine.Tick(1000);
                    var reply=engine.Execute(poll);
                    if (reply.Receipt?.Status!="pending") return reply;
                }
                throw new Exception("Batch stalled");
            }
            foreach (var action in new[]{"place","configure"})
            {
                var (serial,one)=Start(1,action:action);
                var baseline=Finish(serial);
                var (batch,many)=Start(8,action:action);
                var result=Finish(batch);
                Must(baseline.Timing is {Dispatches:96,LargestDispatch:1} &&
                    result.Timing is {Dispatches:12,LargestDispatch:8,SharedNativeCommands:0} &&
                    result.Receipt?.Counts?["verified"]==96 && many.Applied.SequenceEqual(one.Applied) &&
                    many.Applied.Distinct().Count()==96,"serial and grouped results differ");
                Console.WriteLine($"96 {action} steps, {baseline.Timing!.Dispatches} serial vs {result.Timing!.Dispatches} grouped dispatches.");
                var undo=R("undo_edit","selective");
                undo.OriginalId="batch";undo.StepKeys=["k95"];undo.EditApproved=true;
                Must(batch.Execute(undo).Ok && Finish(batch,"selective").Receipt?.Counts?["reversed"]==1 &&
                    many.Reversed.SetEquals(["batch/k95"]) && many.UndoGroups==0,"lost individual undo");
            }
            var (mixed,ordered)=Start(8,4,revise:ops=>ops[2].DependsOn=["k1"]);
            mixed.Tick(1000);
            Must(ordered.Applied.SequenceEqual([0,1]),"dependent ran before verification");
            mixed.Tick(1000);
            Must(ordered.Applied.SequenceEqual([0,1,2]),"dependent was grouped");
            var (overlap,wide)=Start(8,4);
            wide.Wide=true;
            overlap.Tick(1000);
            Must(wide.Sent==1,"overlapping footprints batched");
            var (changed,stale)=Start(8,4,"configure");
            stale.Replaced=2;
            Must(Finish(changed).Receipt?.Status=="partial" && stale.Applied.SequenceEqual([0,1,3]),"changed target edited");
            var (capped,limited)=Start(8,6,budget:3);
            Must(Finish(capped).Receipt?.Counts?["skipped"]==3 && limited.Sent==3,"spending cap bypassed");
            var (low,materials)=Start(8,6);
            materials.Supply=2;
            low.Tick(1000);
            Must(materials.Sent==2,"combined supply exceeded");
            var (interrupted,uncertain)=Start(8,6);
            uncertain.Interrupt=2;
            interrupted.Tick(1000);
            Must(uncertain.Sent==3 && Finish(interrupted).Receipt?.Counts?["unknown"]==1 &&
                uncertain.Applied.SequenceEqual(Enumerable.Range(0,6)),"uncertain write replayed");
            var (cancelled,submitted)=Start(8);
            cancelled.Tick(1000);
            Must(cancelled.Execute(R("cancel_edit","batch")).Ok,"cancel failed");
            var counts=Finish(cancelled).Receipt!.Counts!;
            Must(submitted.Sent==8 && counts["verified"]==8 && counts["cancelled"]==88,"cancel lost in-flight steps");
        }
        finally { (options.MaxGroup,options.AdaptiveBudget)=prior; }
    }
}
