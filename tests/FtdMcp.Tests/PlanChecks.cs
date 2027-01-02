using FtdMcp.Core;
using FtdMcp.Host;
using System.Text.Json;

internal static partial class PlanChecks
{
    private static void Must(bool value,string reason) { if (!value) throw new Exception(reason); }
    private sealed class TestPort : ILivePort, IIndependentEditPort, ILiveGroupPort, IGroupUndoPort, IIdentityPort, IRecoveryPort, IRemovalPlanner, IAdaptivePort, IEngineeringReview
    {
        public bool Independent,Wide;
        public int Interrupt=-1;
        public double? Supply;
        public bool CanBatch(EditOp op,EditStep check)=>Independent;
        public int Reviews;
        public void Review(string ship,EditOp[] operations,Reply reply)
        {
            Reviews++;
            reply.EngineeringWarnings=["reserve "+ship];
            reply.ActiveBrief=new DesignBrief { MinimumPowerReservePercent=15 };
        }
        public void RecordChange(string ship,EditOp op) {}
        public AdaptivePlan? Active;
        public int Activations;
        public int SlowUntil=-1;
        public int UnfundedUntil=-1,SupplyChecks;
        public void ValidateAdaptive(string ship,AdaptivePlan plan,EditOp[] operations)=>plan.Validate();
        public void DescribeTuning(string ship,Reply reply) {}
        public void AdaptiveTick(LiveEdits live) {}
        public void AdaptiveEnd(string? ship)=>Active=null;
        public void ApproveAdaptive(string ship,AdaptivePlan plan,string? operationId=null)
        {
            Active=plan;
            Activations++;
        }
        public string Actor=>"owner";
        public string Name(string ship)=>"Gale";
        public string? Denied(string ship)=>null;
        public Reply Read(Request r)=>Reply.Success("ok");
        public int Replaced=-1;
        public string? FreezeBlock(string ship,EditOp op)=>(op.Cell[2]==Replaced?"new-":"id-")+op.Cell[2];
        public int Groups,UndoGroups,Retries,Sent;
        public int Selections;
        public EditOp[] SelectRemovals(string ship,RemovalSelection selection)
        {
            Selections++;
            Must(selection.Block=="Rubber","wrong source filter");
            return selection.Positions().Select((cell,i)=>new EditOp {
                Action="remove", Key="remove-"+i, Cell=[cell.x,cell.y,cell.z], Rotation=7,
                Priority=i,ExpectedBlock="id-"+cell.z
            }).ToArray();
        }
        public int Changed=-1;
        public int Irreversible=-1;
        public bool Recoverable;
        public bool DeclineRecovery,ThrowOnRecovery;
        public readonly List<int> Applied=new();
        public readonly HashSet<string> Reversed=new();
        public string? BlockUndo;
        public EditStep Check(string ship,EditOp op,string key,ShipRequirements? limits)
        {
            if (op.Cell[2]<UnfundedUntil)
            {
                SupplyChecks++;
                return new(){Status="waiting_materials",Reversible=op.Cell[2]!=Irreversible,Cost=25};
            }
            if (op.Cell[2]<SlowUntil)
            {
                Thread.Sleep(3);
                return new(){Status="waiting_materials",Reversible=true,Cost=1};
            }
            return new() { AvailableMaterials=Supply,Cells=!Independent?[]:Wide?[op.Cell,[0,0,op.Cell[2]+1]]:[op.Cell],
                Reversible=op.Cell[2]!=Irreversible,Status=op.Cell[2]==Changed || op.ExpectedBlock!=null &&
                op.ExpectedBlock!=FreezeBlock(ship,op)?"invalid":"ready",Cost=1 };
        }
        public EditStep Submit(string ship,EditOp op,string key)
        {
            Sent++;
            Applied.Add(op.Cell[2]);
            if (op.Cell[2]==Interrupt) return new() { Status="unknown" };
            return new() {Status="pending",Reversible=true};
        }
        public EditStep Verify(string ship,EditOp op,string key)=>new() {
            Status=Reversed.Contains(key)?"reversed":Recoverable && Retries==0?"partial":"verified",
            Reversible=true,Message="readback" };
        public EditStep Undo(string ship,EditOp op,string key)
        {
            if (BlockUndo==key) return new() {Status="skipped",Message="Changed after preview"};
            Reversed.Add(key);
            return new() {Status="reversed"};
        }
        public int? GroupPumpLimit;
        public Func<EditOp[],bool>? RefuseGroup;
        public readonly List<(int Size,bool Refused)> Offers=new();
        public bool TrySubmitGroup(string ship,EditOp[] ops,string[] keys,out EditStep[] results,int? maxPumps)
        {
            GroupPumpLimit=maxPumps;
            bool refused=RefuseGroup?.Invoke(ops)==true;
            Offers.Add((ops.Length,refused));
            if (refused) { results=[]; return false; }
            Must(ops.All(o=>o.ExpectedBlock==FreezeBlock(ship,o)),"unfrozen native targets");
            Groups++;
            results=ops.Select((o,i)=>Submit(ship,o,keys[i])).ToArray();
            foreach(var step in results) step.Group="group"+Groups;
            return true;
        }
        public bool TryUndoGroup(string ship,EditOp[] ops,string[] keys,out EditStep[] results)
        {
            UndoGroups++;
            results=ops.Select((o,i)=>Undo(ship,o,keys[i])).ToArray();
            return true;
        }
        public EditStep? Recover(string ship,EditOp op,string key,EditStep previous)
        {
            Retries++;
            if (DeclineRecovery) return null;
            if (ThrowOnRecovery) throw new InvalidOperationException("adapter failed");
            return new(){Status="pending",Message="corrected power"};
        }
    }
    private sealed class Bridge(LiveEdits engine) : IBuilder
    {
        public Reply Send(Request r)
        {
            using var m=new MemoryStream();
            Wire.Write(m,r);
            Must(m.Length==Wire.PacketSize(r),"size probe disagrees with framed request");
            Must(m.Length<1048576,"transport exceeded");
            m.Position=0;
            return engine.Execute(Wire.Read<Request>(m));
        }
    }
    private static Request R(string action,string id)=>new(){Protocol=LiveEdits.Protocol,Action=action,OperationId=id,ShipId="ship"};
    private static EditOp Op(int n)=>new(){Key="k"+n,Cell=[0,0,n],Block="Alloy",Action="replace"};
    private static Reply Apply(LiveEdits e,Reply p)
    {
        Must(p.Ok && p.PreviewId!=null,p.Message);
        while (p.Receipt?.Status=="preparing") { e.Tick(100);p=e.Execute(R("verify_edit",p.Receipt.OperationId)); }
        var r=R("apply_edit",p.Receipt!.OperationId);
        r.ConfirmSession=r.EditApproved=true;
        r.PreviewId=p.PreviewId;
        var result=e.Execute(r);
        Must(result.Ok,result.Message);
        return result;
    }
    public static void IdlePreviews()
    {
        var options=LiveOptions.Current;
        int previous=options.PreviewIdleMinutes;
        try
        {
            options.PreviewIdleMinutes=1;
            int now=int.MaxValue-30000;
            var port=new TestPort();
            var e=new LiveEdits(port,new ReceiptStore(null),()=>now);
            Reply Prepare(string id,int cell)
            {
                var request=R("preview_edit",id);
                request.Operations=[Op(cell)];
                var reply=e.Execute(request);
                Must(reply.Ok && reply.PreviewId!=null,reply.Message);
                return reply;
            }
            Apply(e,Prepare("submitted",0));
            var stale=Prepare("stale",1);
            Prepare("reviewed",2);
            var guest=R("preview_edit","guest");
            guest.Requester="guest 2";
            guest.Operations=[Op(20)];
            Must(e.Execute(guest).PreviewId!=null,"guest preview failed");
            var before=e.Execute(R("edit_status","capacity")).Capacity;
            now=unchecked(now+40000);
            Must(e.Execute(R("verify_edit","reviewed")).Ok,"review failed");
            now+=21000;
            // Check the overlay first. Any request would expire previews by itself.
            Must(e.Ghosts().Any(g=>g.key=="stale/k1"),"preview expired early");
            e.Tick(100);
            Must(!e.Ghosts().Any(g=>g.key=="stale/k1"),"idle preview stayed in the overlay");
            Must(e.Ghosts().Any(g=>g.key=="guest/k20"),"guest proposal expired with local previews");
            Must(e.Execute(R("edit_status","capacity")).Capacity>before,"idle draft still charged");
            Must(e.Execute(R("verify_edit","reviewed")).Ok,"review failed to renew draft");
            var apply=R("apply_edit","stale");
            apply.PreviewId=stale.PreviewId;
            apply.ConfirmSession=apply.EditApproved=true;
            Must(!e.Execute(apply).Ok && !e.Execute(R("verify_edit","stale")).Ok,"expired preview accepted");
            e.Tick(100);
            Must(e.Execute(R("verify_edit","submitted")).Receipt?.Status=="verified","submitted work lost");
            var asked=Prepare("asked",4);
            var approve=R("apply_edit","asked");
            approve.PreviewId=asked.PreviewId;
            now+=50000;
            Must(!e.Execute(approve).Ok,"unapproved replacement accepted");
            now+=50000;
            approve.ConfirmSession=approve.EditApproved=true;
            Must(e.Execute(approve).Ok,"preview expired while the player was being asked");
            e.Tick(100);
            e.Tick(100);
            Must(e.Execute(R("verify_edit","asked")).Receipt?.Status=="verified","approved preview was not applied");
            var undo=R("undo_edit","undo");
            undo.PreviewOnly=true;
            undo.OriginalId="submitted";
            Must(e.Execute(undo).Ok,"undo lost");

            Request Part(int index)
            {
                var r=R("preview_edit","multipart-idle");
                r.Part=index;
                r.Parts=2;
                r.Operations=[Op(index+3)];
                return r;
            }
            Must(e.Execute(Part(0)).Staged==1,"initial stage failed");
            var original=e.Execute(Part(1));
            Must(original.PreviewId!=null,"multipart preview failed");
            now+=59000;
            Must(e.Execute(Part(0)).Staged==1,"retry stage failed");
            now+=2000;
            Must(e.Execute(Part(1)).PreviewId==original.PreviewId,"matching retry expired between parts");
            now+=59000;
            var changed=Part(0);
            changed.Operations=[Op(10)];
            Must(!e.Execute(changed).Ok,"changed retry accepted");
            now+=2000;
            Must(!e.Execute(R("verify_edit","multipart-idle")).Ok,"changed retry extended preview lifetime");

            port.SlowUntil=100;
            var slow=R("preview_edit","slow");
            slow.Operations=Enumerable.Range(5,30).Select(Op).ToArray();
            Must(e.Execute(slow).Receipt?.Status=="preparing","expected ongoing preparation");
            now+=61000;
            e.Tick(500);
            Must(e.Execute(R("verify_edit","slow")).Ok,"expired during preflight");
            options.PreviewIdleMinutes=0;
            now+=120000;
            e.Tick();
            Must(e.Execute(R("verify_edit","slow")).Ok,"expiry disabled");
            options.PreviewIdleMinutes=1;
            now+=61000;
            Must(!e.Execute(R("verify_edit","slow")).Ok,"missed expiry between ticks");
        }
        finally { options.PreviewIdleMinutes=previous; }
    }

    public static void RejectedPreviewHistory()
    {
        var options=LiveOptions.Current;
        int memory=options.PlanMemoryMiB;
        try
        {
            options.PlanMemoryMiB=8;
            var engine=new LiveEdits(new TestPort(),new ReceiptStore(null));
            var first=R("preview_edit","original");
            first.Operations=Enumerable.Range(0,520).Select(Op).ToArray();
            Apply(engine,engine.Execute(first));
            for(int i=0;i<530;i++) engine.Tick(100);
            var undo=R("undo_edit","reverse");
            undo.OriginalId="original";
            undo.PreviewOnly=true;
            void CheckHistory() => Must(engine.Execute(undo).Receipt?.Counts?["queued"]==520,
                "Rejected preview retired the original undo history.");
            CheckHistory();

            var invalid=R("preview_edit","duplicate");
            invalid.Operations=Enumerable.Range(0,200).Select(Op).ToArray();
            invalid.Operations[^1].Key="k0";
            var rejected=engine.Execute(invalid);
            Must(!rejected.Ok && rejected.Message.Contains("unique step keys"),rejected.Message);
            CheckHistory();

            var part=R("preview_edit","multipart");
            part.Part=0;
            part.Parts=2;
            part.Operations=Enumerable.Range(0,200).Select(Op).ToArray();
            Must(engine.Execute(part).Staged==1,"could not stage a valid first part");
            CheckHistory();
            part.Part=1;
            part.Operations=[Op(0)];
            rejected=engine.Execute(part);
            Must(!rejected.Ok && rejected.Message.Contains("unique step keys"),rejected.Message);
            CheckHistory();

            var valid=R("preview_edit","valid");
            valid.Operations=Enumerable.Range(0,200).Select(Op).ToArray();
            Must(engine.Execute(valid).Ok && !engine.Execute(undo).Ok,"valid plan did not reclaim space");
        }
        finally { options.PlanMemoryMiB=memory; }
    }

    public static void Multi()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var tools=new BuilderTools(new Bridge(engine));
        var ops=Enumerable.Range(0,360).Select(Op).ToArray();
        ops[0].DependsOn=["k359"];
        ops[0].Priority=9;
        Reply Send()=>JsonSerializer.Deserialize<Reply>(tools.PreviewEdit("ship",ops,"linked"))!;
        var p=Send();
        Must(p.Ok && p.Receipt?.Total==360 && p.Display is {DetailUsed:"summary",Returned:0} && p.NextOffset==null,p.Message);
        Must(Send().PreviewId==p.PreviewId && port.Sent==0,"idempotent upload");
        ops[359].Block="Metal";
        Must(!Send().Ok,"accepted a changed final part after a matching first part");
        ops[359].Block="Alloy";
        ops[2].Block="Metal";
        Must(!Send().Ok,"accepted changed part");
        Apply(engine,p);
        port.Changed=15;
        for(int i=0;i<400 && engine.Execute(R("verify_edit","linked")).Receipt?.Status=="pending";i++) engine.Tick(100);
        var result=engine.Execute(R("verify_edit","linked"));
        Must(result.Receipt?.Status=="partial" && port.Sent==359 && !port.Applied.Contains(15),result.Message);
        Must(port.Groups>0 && port.Groups<180 && port.Applied[0]==359 && port.Applied.Distinct().Count()==359,"grouping or dependency failure");
        var page=R("verify_edit","linked");
        page.Offset=345;
        Must(engine.Execute(page).Receipt?.Steps[0].Key=="k345","page offset");
        var all=new HashSet<string>();
        page.Offset=0;
        do
        {
            var slice=engine.Execute(page);
            Must(slice.Receipt!.Offset==all.Count && slice.Receipt.Steps.All(s=>all.Add(s.Key)),"duplicate readback");
            if (slice.NextOffset==null) break;
            page.Offset=slice.NextOffset.Value;
        } while(true);
        Must(all.Count==360,"incomplete readback");
        var cancel=R("preview_edit","cancelset");
        cancel.Operations=Enumerable.Range(0,150).Select(Op).ToArray();
        port.Changed=-1;
        Apply(engine,engine.Execute(cancel));
        engine.Tick(100);
        int stop=port.Sent-359;
        Must(stop>1 && stop<150 && engine.Execute(R("cancel_edit","cancelset")).Ok,"group not cancellable");
        engine.Tick(100);
        var counts=engine.Execute(R("verify_edit","cancelset")).Receipt!.Counts!;
        Must(counts["verified"]==stop && counts["cancelled"]==150-stop && port.Sent==359+stop,"cancellation replay");
        var undo=R("undo_edit","undo-subset");
        undo.OriginalId="cancelset";
        undo.EditApproved=true;undo.StepKeys=["k0"];
        undo.PreviewOnly=true;
        var estimate=engine.Execute(undo);
        Must(estimate.Receipt?.Steps[0].Status=="skipped" && port.UndoGroups==0,"shared group protection");
        undo.PreviewOnly=false;undo.StepKeys=null;
        Must(engine.Execute(undo).Ok,"undo request");
        engine.Tick(100);
        Must(port.UndoGroups==1 && port.Reversed.Count==stop,"native inverse was not called exactly once");
        Console.WriteLine($"360 targets, {port.Groups-1} grouped calls and {359-port.Applied.Take(359).Distinct().Count()} duplicate writes. Cancellation settled {stop} targets.");
    }
    public static void GroupRetry()
    {
        var options=LiveOptions.Current;
        var prior=(options.MaxGroup,options.AdaptiveBudget);
        try
        {
            options.AdaptiveBudget=false;
            options.MaxGroup=32;
            (TestPort Port,Reply Result,int MostOffers) Run(int count,Func<EditOp[],bool> refuse,Action<LiveEdits,int>? during=null)
            {
                var port=new TestPort { RefuseGroup=refuse };
                var engine=new LiveEdits(port,new ReceiptStore(null));
                var request=R("preview_edit","swap");
                request.Operations=Enumerable.Range(0,count).Select(Op).ToArray();
                Apply(engine,engine.Execute(request));
                int most=0;
                for (int i=0;i<600;i++)
                {
                    int before=port.Offers.Count;
                    engine.Tick(1000);
                    most=Math.Max(most,port.Offers.Count-before);
                    during?.Invoke(engine,i);
                    var reply=engine.Execute(R("verify_edit","swap"));
                    if (reply.Receipt?.Status!="pending") return (port,reply,most);
                }
                throw new Exception("Swap stalled");
            }
            void Complete((TestPort Port,Reply Result,int MostOffers) run,int count)
            {
                Must(run.Result.Receipt?.Counts?["verified"]==count && run.Port.Applied.SequenceEqual(Enumerable.Range(0,count)),
                    "a refused group lost, repeated or reordered a step");
                Must(run.MostOffers<=1,"repeated a group search within one frame");
                var offers=run.Port.Offers;
                for (int i=1;i<offers.Count;i++)
                    if (offers[i-1] is {Refused:true,Size:>2} last)
                        Must(offers[i].Size==(last.Size+1)/2,"did not halve a refused group");
            }

            // One pair that cannot go together used to send every block before it alone.
            var pair=Run(64,ops=>ops.Any(o=>o.Cell[2]==30) && ops.Any(o=>o.Cell[2]==31));
            Complete(pair,64);
            Must(pair.Result.Timing is {Dispatches:<=8,LargestDispatch:>=16},$"small groups remained: {pair.Result.Timing?.Dispatches}");

            var small=Run(64,ops=>ops.Length>8);
            Complete(small,64);
            Must(small.Result.Timing is {Dispatches:<=9,LargestDispatch:8},"a smaller safe group was not used");
            // The full size is offered again after each dispatch.
            Must(small.Port.Offers.Count(o=>o.Size==32)>=4,"kept a reduced group size");

            var never=Run(9,_=>true);
            Complete(never,9);
            Must(never.Result.Timing is {Dispatches:9,LargestDispatch:1} && never.Port.Groups==0,"no serial fallback");

            // Cancelling between two offers must leave every step unsent.
            var stopped=Run(64,_=>true,(engine,tick)=>{ if (tick==0) Must(engine.Execute(R("cancel_edit","swap")).Ok,"cancel between offers"); });
            Must(stopped.Port.Sent==0 && stopped.Result.Receipt?.Counts?["cancelled"]==64,"a retry survived cancellation");
            Console.WriteLine($"64 swaps with one inseparable pair: {pair.Result.Timing!.Dispatches} dispatches, largest {pair.Result.Timing.LargestDispatch}.");
        }
        finally { (options.MaxGroup,options.AdaptiveBudget)=prior; }
    }
    public static void UploadRecovery()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var tools=new BuilderTools(new Bridge(engine));
        Reply Part(int part)=>JsonSerializer.Deserialize<Reply>(
            tools.PreviewEdit("ship",[Op(part)],"transfer",part:part,parts:3))!;
        Reply Poll()=>JsonSerializer.Deserialize<Reply>(tools.VerifyEdit("transfer").GetAwaiter().GetResult())!;
        var original=R("preview_edit","transfer");
        original.Operations=[Op(9)];
        var old=engine.Execute(original);
        Must(old.PreviewId!=null && JsonSerializer.Deserialize<Reply>(tools.Cancel(shipId:"ship",
            operationId:"transfer",previewId:old.PreviewId))!.Ok,"could not retire first preview");
        Must(Part(0).Staged==1 && Part(1).Staged==2,"failed upload");
        var status=engine.Execute(R("edit_status","status"));
        Must(status.PendingEdits?.Contains("transfer")==true && status.Offer==null,"invisible unfinished upload");
        var other=R("edit_status","status");other.ShipId="twin";
        Must(engine.Execute(other).PendingEdits?.Contains("transfer")!=true,"upload appeared on wrong ship");
        var poll=Poll();
        Must(poll.Ok && poll.Receipt is {Status:"uploading",OperationId:"transfer",ShipId:"ship"} &&
            poll.Staged==2 && poll.PreviewId==null && poll.Offer==null,"unable to identify next part after a timeout");
        Must(!JsonSerializer.Deserialize<Reply>(tools.Cancel(shipId:"ship",operationId:"transfer",
            previewId:old.PreviewId))!.Ok,"stale preview cancellation discarded another upload");
        var attempt=R("apply_edit","transfer");attempt.EditApproved=attempt.ConfirmSession=true;
        Must(!engine.Execute(attempt).Ok && !engine.HasSessionApproval("ship"),"accepted unfinished plan");
        Must(Part(0).Staged==1 && Poll().Staged==2,"duplicate part rewound the upload");
        var final=Part(2);
        Must(final.Receipt is {Status:"preview",Total:3} && final.PreviewId!=null && port.Sent==0,
            "did not resume the exact preview");
        Apply(engine,final);
        for(int i=0;i<6;i++) engine.Tick(100);
        Must(port.Sent==3 && port.Applied.Distinct().Count()==3,"resumption duplicated a write");
    }

    public static void CancellationReadback()
    {
        foreach (var revoke in new[]{false,true})
        {
            var port=new TestPort();
            var engine=new LiveEdits(port,new ReceiptStore(null));
            var request=R("preview_edit","cancel");
            request.Operations=Enumerable.Range(1,4).Select(i=>new EditOp { Cell=[0,0,i],Block="Alloy" }).ToArray();
            Apply(engine,engine.Execute(request));
            engine.Tick(100);
            Must(port.Sent==1,"expected one submitted placement");
            var cancel=R("cancel_edit","cancel");cancel.Revoke=revoke;
            cancel.Detail="summary";
            var stopped=engine.Execute(cancel);
            Must(stopped.Ok && (revoke || stopped.Display is { Total:4, ExceptionTotal:3, Returned:3 } &&
                stopped.Receipt?.Counts?["pending"]==1),"cancel failed or hid submitted work");
            var poll=R("verify_edit","cancel");
            var now=engine.Execute(poll).Receipt!;
            Must(now.Counts is {} counts && counts.GetValueOrDefault("cancelled")==3 && counts["pending"]==1,
                "cancelled work still advertised as queued until the game responds");
            engine.Tick(100);
            var settled=engine.Execute(poll).Receipt!;
            Must(settled.Counts!["cancelled"]==3 && settled.Counts["verified"]==1 &&
                settled.Status=="partial" && port.Sent==1 && engine.HasSessionApproval("ship")!=revoke,
                "cancellation changed the submitted work or the wrong grant");
        }
    }

    public static void MixedApproval()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var draft=R("preview_edit","mixed");
        var add=Op(1);add.Action="place";
        draft.Operations=[add,Op(2)];
        var preview=engine.Execute(draft);
        var commit=R("apply_edit","mixed");
        commit.PreviewId=preview.PreviewId;
        commit.ConfirmSession=true;
        var rejected=engine.Execute(commit);
        engine.Tick(100);
        Must(!rejected.Ok && port.Sent==0 && !engine.HasSessionApproval("ship"),
            "missing editApproved consumed a mixed plan or granted the ship");
        commit.EditApproved=true;
        Must(engine.Execute(commit).Ok,"refused corrected approval for the same preview");
        for (int i=0;i<4;i++) engine.Tick(100);
        Must(port.Sent==2,"reviewed plan not applied exactly once");
        var direct=R("apply_edit","mixed-direct");
        direct.Operations=draft.Operations;
        Must(engine.Execute(direct).PreviewId!=null,"unapproved immediate replacement did not produce a preview");
        var undo=R("undo_edit","mixed-reverse");
        undo.OriginalId="mixed";
        Must(!engine.Execute(undo).Ok,"undo silently dropped an unapproved replacement");
        undo.EditApproved=true;
        Must(engine.Execute(undo).Ok,"corrected undo approval was consumed");
        for(int i=0;i<4;i++) engine.Tick(100);
        Must(port.Reversed.Count==2 && port.Sent==2,"partial writes under missing approval");
    }

    public static void ShipScope()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var initial=R("preview_edit","first");
        initial.Operations=[Op(1)];
        Apply(engine,engine.Execute(initial));
        engine.Tick(100);engine.Tick(100);
        var upload=R("preview_edit","upload");
        upload.Part=0;upload.Parts=2;upload.Operations=[Op(2)];
        Must(engine.Execute(upload).Ok && !engine.IsIdleAndApproved("ship"),"tuning ran during multipart upload");
        Must(engine.Execute(R("cancel_edit","upload")).Ok && engine.IsIdleAndApproved("ship"),"upload cancellation did not resume tuning");
        port.SlowUntil=2;
        var second=R("preview_edit","second");
        second.ShipId="twin";second.Operations=Enumerable.Range(0,12).Select(Op).ToArray();
        var preview=engine.Execute(second);
        Must(preview.Receipt?.Status=="preparing","expected multi-frame preview");
        var firstPoll=R("verify_edit","first");firstPoll.ShipId=null;
        engine.Tick(100);
        var first=engine.Execute(firstPoll);
        Must(first.ApprovedShipId=="ship" && first.Offer==null && first.PendingEdits?.Length==0,"unrelated copy's offer leaked");
        var poll=R("verify_edit","second");poll.ShipId=null;
        var answer=engine.Execute(poll);
        Must(answer.ApprovedShipId==null && answer.Offer?.ShipId=="twin","approval from the wrong copy");
        Must(answer.EngineeringWarnings?.Single()=="reserve twin" && answer.ActiveBrief?.MinimumPowerReservePercent==15,
            "lost review on completing preflight");
        int before=port.Reviews;
        answer.ActiveBrief!.MinimumPowerReservePercent=90;
        answer.EngineeringWarnings![0]="mutated";
        poll.Summary=true;
        var compact=engine.Execute(poll);
        Must(compact.EngineeringWarnings?.Single()=="reserve twin" && compact.ActiveBrief?.MinimumPowerReservePercent==15 &&
            port.Reviews==before,"review aliasing or redundant full scan");
    }

    public static void UndoAtCapacity()
    {
        var options=LiveOptions.Current;
        var prior=(options.PlanMemoryMiB,options.MaxGroup,options.AdaptiveBudget);
        try
        {
            // Keep each step independently reversible even at the smallest plan budget.
            (options.PlanMemoryMiB,options.MaxGroup,options.AdaptiveBudget)=(8,1,false);
            var port=new TestPort();
            var engine=new LiveEdits(port,new ReceiptStore(null));
            var plan=R("preview_edit","large");
            plan.Operations=Enumerable.Range(0,600).Select(Op).ToArray();
            Apply(engine,engine.Execute(plan));
            for(int i=0;i<610;i++) engine.Tick(100);
            Must(engine.Execute(R("verify_edit","large")).Receipt?.Counts?["verified"]==600,
                "large reversible plan did not settle");
            var capacity=engine.Execute(R("edit_status","status")).Capacity;
            var undo=R("undo_edit","one");
            undo.OriginalId="large";
            undo.PreviewOnly=true;
            var preview=engine.Execute(undo);
            Must(preview.Receipt?.Counts?["queued"]==600,preview.Message);
            undo.StepKeys=["k42"];
            preview=engine.Execute(undo);
            Must(preview.Receipt?.Counts?["queued"]==1 && port.Reversed.Count==0,preview.Message);
            undo.PreviewOnly=false;
            undo.EditApproved=true;
            Must(engine.Execute(undo).Ok,"selective undo refused at capacity");
            var competing=R("preview_edit","competing");
            competing.Operations=Enumerable.Range(0,150).Select(Op).ToArray();
            Must(!engine.Execute(competing).Ok,"an active undo lost its reserved space");
            engine.Tick(100);
            Must(port.Reversed.SetEquals(["large/k42"]),"selective undo reversed the wrong steps");
            Must(engine.Execute(R("verify_edit","one")).Receipt?.Counts?["reversed"]==1,
                "selective undo receipt unavailable");
            Must(engine.Execute(undo).Receipt?.Counts?["reversed"]==1,"undo retry lost its recorded result");

            undo.OperationId="rest";
            undo.StepKeys=null;
            var rest=engine.Execute(undo);
            Must(rest.Receipt?.Counts?["queued"]==599,rest.Message);
            for(int i=0;i<610;i++) engine.Tick(100);
            Must(port.Reversed.Count==600 && engine.Execute(R("verify_edit","rest")).Receipt?.Counts?["reversed"]==599,
                "remaining changes did not reverse");
            Must(engine.Execute(R("edit_status","status")).Capacity==capacity,"undo leaked plan capacity");
        }
        finally { (options.PlanMemoryMiB,options.MaxGroup,options.AdaptiveBudget)=prior; }
    }

    public static void UndoPages()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var r=R("preview_edit","large");
        r.Requirements=new(){MaxPumps=1};
        r.Operations=Enumerable.Range(0,360).Select(Op).ToArray();
        Apply(engine,engine.Execute(r));
        for(int i=0;i<400 && engine.Execute(R("verify_edit","large")).Receipt?.Status=="pending";i++) engine.Tick(100);
        var undo=R("undo_edit","reverse");
        Must(port.GroupPumpLimit==1,"plan limit did not reach grouped dispatch");
        undo.OriginalId="large";
        undo.PreviewOnly=true;
        undo.Detail="auto";
        var overview=engine.Execute(undo);
        Must(overview.Display is { DetailUsed:"summary", ReadTool:"undo_edit", Total:360 } &&
            overview.Display.Eligible+overview.Display.Blocked==360 && port.Reversed.Count==0,"undo totals");
        var reviewed=new HashSet<string>();
        do
        {
            var slice=JsonSerializer.Deserialize<Reply>(new BuilderTools(new Bridge(engine))
                .UndoEdit("ship","large","reverse",previewOnly:true,offset:undo.Offset,detail:"full"))!;
            Must(slice.Ok && slice.Receipt!.Offset==reviewed.Count && slice.Receipt.Steps.All(s=>reviewed.Add(s.Key)),
                "large undo preview repeated the first page");
            if (slice.NextOffset==null) break;
            undo.Offset=slice.NextOffset.Value;
        } while(true);
        Must(reviewed.Count==360 && port.Reversed.Count==0,"incomplete undo eligibility or accidental write");
        undo.PreviewOnly=false;
        undo.EditApproved=true;
        Must(!engine.Execute(undo).Ok,"an offset must not silently execute the entire undo");
        undo.Offset=0;
        Must(engine.Execute(undo).Ok,"the preview reserved the operation ID");
    }

    public static void ReviewedReversal()
    {
        foreach (bool alreadyReviewed in new[]{false,true})
        {
            var port=new TestPort { Irreversible=alreadyReviewed?1:-1 };
            var edits=new LiveEdits(port,new ReceiptStore(null));
            var request=R("preview_edit","routine");
            request.Operations=[new() { Action="configure",Cell=[0,0,1],Settings=new(){["manoeuvre"]="ship"} }];
            var preview=edits.Execute(request);
            Must(preview.Receipt!.Steps.Single().Reversible!=alreadyReviewed,"unexpected preview reversibility");
            Apply(edits,preview);
            port.Irreversible=1;
            edits.Tick(100);
            Must(port.Sent==(alreadyReviewed?1:0),"only an explicitly reviewed installation may run");
        }
        var delayed=new TestPort();
        var queue=new LiveEdits(delayed,new ReceiptStore(null));
        var unfunded=R("preview_edit","unfunded");
        unfunded.Operations=[Op(1)];
        Apply(queue,queue.Execute(unfunded));
        delayed.Irreversible=1;
        delayed.UnfundedUntil=2;
        queue.Tick(100);
        Must(queue.Execute(R("verify_edit","unfunded")).Receipt!.Steps.Single().Status=="skipped" &&
            delayed.Sent==0,"waiting for materials must not discard reviewed reversibility");

        var group=new TestPort();
        var engine=new LiveEdits(group,new ReceiptStore(null));
        var replace=R("preview_edit","replacement");
        replace.Operations=[Op(1),Op(2)];
        Apply(engine,engine.Execute(replace));
        group.Irreversible=2;
        for(int i=0;i<4;i++) engine.Tick(100);
        Must(group.Applied.SequenceEqual([1]),"a grouped sibling lost safe reversal after preview");
    }
    public static void DependencyIdentity()
    {
        var port=new TestPort();
        var e=new LiveEdits(port,new ReceiptStore(null));
        var placement=Op(1);placement.Action="place";
        var unrelated=Op(2);unrelated.Action="remove";unrelated.DependsOn=["k1"];
        var configure=Op(1);configure.Key="tune";configure.Action="configure";configure.DependsOn=["k1"];
        var r=R("preview_edit","dependent");
        r.Operations=[placement,unrelated,configure];
        var preview=e.Execute(r);
        var frozen=e.Execute(R("verify_edit","dependent")).Suggested!;
        Must(frozen[1].ExpectedBlock=="id-2","unrelated dependency disabled original-target protection");
        Must(frozen[2].ExpectedBlock==null,"planned drive bound to pre-placement state");
        Apply(e,preview);
        port.Replaced=2;
        for(int i=0;i<6;i++) e.Tick(100);
        Must(port.Applied.SequenceEqual([1,1]),"a changed dependent target was edited");
    }
    public static void Selections()
    {
        var port=new TestPort();
        var e=new LiveEdits(port,new ReceiptStore(null));
        var tools=new BuilderTools(new Bridge(e));
        var selection=new ReplacementSelection{Block="Rubber",WithBlock="Alloy",Min=[0,0,0],Max=[0,0,359]};
        Reply Preview()=>JsonSerializer.Deserialize<Reply>(tools.PreviewEdit("ship",operationId:"refit",replace:selection))!;
        var p=Preview();
        Must(p.Ok && p.Receipt?.Total==360,p.Message);
        Must(Preview().PreviewId==p.PreviewId && port.Selections==1,"selection was recomputed");
        selection.WithBlock="Metal";
        Must(!Preview().Ok && port.Selections==1,"changed selector reused preview");
        var page=R("verify_edit","refit");page.Offset=359;
        var op=e.Execute(page).Suggested?.Single();
        Must(op is {Action:"replace",Block:"Alloy",Rotation:7,ExpectedBlock:"id-359"},"lost source orientation or identity");
        Apply(e,p);
        for(int i=0;i<400 && port.Sent<360;i++) e.Tick(100);
        Must(port.Sent==360 && port.Applied.Distinct().Count()==360 && port.Groups>0,"incorrect replacement target set");
    }
    public static void CombinedUndo()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        foreach (string id in new[]{"first","second"})
        {
            var placement=Op(1); placement.Action="place";
            var setting=Op(2); setting.Action="configure"; setting.DependsOn=["k1"];
            setting.Settings=new(){["powerScale"]="0.6"};
            var preview=R("preview_edit",id);
            preview.Operations=[placement,setting];
            Apply(engine,engine.Execute(preview));
            for(int i=0;i<5;i++) engine.Tick(100);
            Must(engine.Execute(R("verify_edit",id)).Receipt?.Status=="verified","source plan failed");
        }
        var undo=R("undo_edit","combined");
        undo.OriginalId="first";undo.OriginalIds=["second"];undo.EditApproved=true;
        undo.PreviewOnly=true;undo.StepKeys=["first/k1"];
        var previewOnly=engine.Execute(undo);
        Must(previewOnly.Receipt?.Steps.All(s=>s.Status=="skipped")==true,"retained dependency lost");
        undo.StepKeys=null;undo.TuningOnly=true;
        var eligible=engine.Execute(undo).Receipt!.Steps.Where(s=>s.Status=="queued").Select(s=>s.Key);
        Must(eligible.SequenceEqual(new[]{"second/k2","first/k2"}) && port.Reversed.Count==0,"wrong preview order");
        undo.PreviewOnly=false;
        Must(engine.Execute(undo).Ok,"multi-plan undo rejected");
        undo.PreviewOnly=true;
        Must(!engine.Execute(undo).Ok,"an executed undo ID masqueraded as a fresh eligibility review");
        undo.PreviewOnly=false;
        Must(engine.Execute(undo).Receipt?.Status=="pending","lost the submitted undo on retry");
        for(int i=0;i<5;i++) engine.Tick(100);
        Must(port.Reversed.SetEquals(["second/k2","first/k2"]),"multi-plan undo changed placements");
    }
    public static void UndoConflict()
    {
        var port=new TestPort();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var foundation=Op(1);foundation.Action="place";
        var mount=Op(2);mount.Action="place";mount.DependsOn=["k1"];
        var drive=Op(3);drive.Action="place";drive.DependsOn=["k2"];
        var separate=Op(4);separate.Action="place";
        var r=R("preview_edit","build/a");
        r.Operations=[foundation,mount,drive,separate];
        Apply(engine,engine.Execute(r));
        for(int i=0;i<8;i++) engine.Tick(100);
        var undo=R("undo_edit","reverse/a");
        undo.OriginalId="build/a";
        port.BlockUndo="build/a/k3";
        Must(engine.Execute(undo).Ok,"undo rejected");
        for(int i=0;i<8;i++) engine.Tick(100);
        Must(port.Reversed.SetEquals(["build/a/k4"]),"blocked undo removed a prerequisite");
        port.BlockUndo=null;
        undo.OperationId="reverse/b";undo.PreviewOnly=true;
        var steps=engine.Execute(undo).Receipt!.Steps;
        Must(steps.Single(s=>s.Key=="k4").Status=="skipped" && steps.Count(s=>s.Status=="queued")==3,"undo of reversed step offered twice");
        undo.PreviewOnly=false;
        Must(engine.Execute(undo).Ok,"retry of remaining eligible steps failed");
        for(int i=0;i<8;i++) engine.Tick(100);
        Must(port.Reversed.Count==4,"unblocked steps left behind");
    }
    public static void AdaptiveApproval()
    {
        var port=new TestPort();
        var e=new LiveEdits(port,new ReceiptStore(null));
        var r=R("preview_edit","policy");
        r.Operations=[Op(1)];
        r.AdaptivePlan=new(){Profile="surface_ship",Drives=[new(){Cell=[0,0,1]}],MaxYawAssist=.25};
        var draft=e.Execute(r);
        r.AdaptivePlan.MaxYawAssist=1;
        r.AdaptivePlan.Drives[0].Cell[2]=8;
        e.Tick(100);
        Must(port.Active==null && port.Sent==0,"unapproved preview executed");
        Apply(e,draft);
        e.Tick(100);
        Must(port.Active==null && port.Sent==1,"adaptive policy started before verification");
        e.Tick(100);
        Must(port.Active?.MaxYawAssist==.25 && port.Active.Drives[0].Cell[2]==1,"policy changed after review");
        var stop=R("cancel_edit","policy");
        Must(e.Execute(stop).Ok && port.Active!=null,"stale cancel stopped a verified policy");
        stop.Revoke=true;
        Must(e.Execute(stop).Ok && port.Active==null,"revoke left policy active");
        r.OperationId="partial-policy";
        Apply(e,e.Execute(r));
        port.Changed=1;
        for(int i=0;i<3;i++) e.Tick(100);
        Must(port.Activations==1 && port.Active==null,"failed work activated policy");
    }

    public static void MaterialRescan()
    {
        var port=new TestPort { UnfundedUntil=6 };
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var r=R("preview_edit","mixed-cost");
        r.Operations=Enumerable.Range(0,16).Select(i=>new EditOp {
            Key="p"+i,Action="place",Cell=[0,0,i],Block="Alloy",Priority=i<6?10:0
        }).ToArray();
        r.Operations[1].DependsOn=["p0"];
        Apply(engine,engine.Execute(r));
        port.SupplyChecks=0;
        for(int i=0;i<8;i++) engine.Tick(100);
        Must(port.Sent==8 && port.SupplyChecks==5,
            $"Rechecked an unfunded prefix {port.SupplyChecks} times for {port.Sent} independent placements.");
        Console.WriteLine($"Mixed plan, {port.SupplyChecks} unavailable material checks during {port.Sent} independent placements.");
        port.UnfundedUntil=-1;
        Thread.Sleep(780);
        engine.Tick(100);
        Must(port.Applied.Last()==0,"newly funded high-priority work stayed behind cheaper placements");
        for(int i=0;i<10;i++) engine.Tick(100);
        Must(port.Applied.Count==16 && port.Applied.Distinct().Count()==16 && port.Applied[9]==1 &&
            engine.Execute(R("verify_edit","mixed-cost")).Receipt?.Status=="verified",
            "resumed out of dependency order or lost work");
    }

    public static void MaterialBudget()
    {
        var port=new TestPort { SlowUntil=5 };
        var e=new LiveEdits(port,new ReceiptStore(null));
        var r=R("preview_edit","materials");
        r.Operations=Enumerable.Range(0,6).Select(Op).ToArray();
        Apply(e,e.Execute(r));
        e.Tick(1);
        Must(port.Sent==0,"slow material checks exhausted a frame");
        for(int i=0;i<12;i++) e.Tick(1);
        Must(port.Applied.SequenceEqual([5]),"eligible work starved behind repeated material checks");
    }
    public static void Repair()
    {
        foreach (bool throws in new[]{false,true})
        {
            var adapter=new TestPort { Recoverable=true,DeclineRecovery=!throws,ThrowOnRecovery=throws };
            var live=new LiveEdits(adapter,new ReceiptStore(null));
            var request=R("preview_edit","alloy");
            request.Operations=[new(){Action="place",Block="Alloy",Cell=[0,0,0]}];
            Apply(live,live.Execute(request));
            for(int i=0;i<4;i++) live.Tick(100);
            var receipt=live.Execute(R("verify_edit","alloy")).Receipt!;
            var report=live.Execute(R("edit_status","events"));
            Must(adapter.Sent==1 && adapter.Retries==1,"repeated recovery");
            if (throws)
                Must(receipt is { Status:"unknown", Recoveries:1 } &&
                    report.Reports!.Single().Details.Contains("adapter failed"),"missing recovery failure");
            else
                Must(receipt is { Status:"partial", Recoveries:0 } &&
                    receipt.Steps.Single() is { Recovery:null,ReportCursor:null,Message:"readback" } &&
                    report.Reports?.Length==0 && report.Cursor==0,"declined recovery reported as an attempt");
        }
        var port=new TestPort {Recoverable=true};
        var store=new ReceiptStore(null);
        var e=new LiveEdits(port,store);
        var pre=R("preview_edit","repair");
        var drive=Op(3);drive.Action="place";drive.Settings=new(){["powerScale"]="0.7"};
        pre.Operations=[drive];
        var p=e.Execute(pre);
        var bad=R("apply_edit","repair");bad.PreviewId=p.PreviewId;bad.ConfirmSession=true;
        Must(!e.Execute(bad).Ok && port.Sent==0,"unapproved power settings");
        Apply(e,p);
        for(int i=0;i<5;i++) e.Tick(100);
        Must(port.Sent==1 && port.Retries==1,"drive recovery replay");
        var check=R("verify_edit","repair");check.Summary=true;
        Must(e.Execute(check).Receipt is {Status:"verified",Recoveries:1},"recovery missing from compact reply");
        var reconnect=new LiveEdits(port,store);
        var status=R("edit_status","status");
        var recent=reconnect.Execute(status);
        Must(recent.Reports?.Single().Details.Contains("corrected power")==true,"lost report on reconnect");
        status.Since=recent.Cursor!.Value;
        Must(reconnect.Execute(status).Reports?.Length==0,"duplicate report after cursor");
        var path=Path.GetTempFileName();
        try
        {
            File.WriteAllText(path,"{\"FrameBudgetMs\":4,\"PageSize\":16,\"PreviewIdleMinutes\":0}");
            var cfg=LiveOptions.Load(path);
            Must(cfg is {FrameBudgetMs:4,PageSize:16,MaxGroup:32,PreviewIdleMinutes:0,Warning:null},cfg.Warning??"options");
            File.WriteAllText(path,"{\"PreviewIdleMinutes\":1441}");
            Must(LiveOptions.Load(path) is {Warning:not null,PreviewIdleMinutes:30},"invalid preview timeout");
            File.WriteAllText(path,"{\"FrameBudgetMs\":999}");
            Must(LiveOptions.Load(path).Warning!=null,"invalid budget");
        }
        finally {File.Delete(path);}
    }
}
