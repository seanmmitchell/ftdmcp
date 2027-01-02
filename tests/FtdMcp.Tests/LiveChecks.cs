using FtdMcp.Core;
using FtdMcp.Host;

internal static class LiveChecks
{
    private static void Assert(bool check,string reason) { if (!check) throw new Exception(reason); }
    private sealed class Port : ILivePort, IEngineeringReview, IRemovalPlanner, IHistoryPort
    {
        public readonly List<string> Released=new();
        public void Release(string[] keys)=>Released.AddRange(keys);
        public string Actor { get; set; }="builder";
        public string Name(string id)=>"Sirocco";
        public string? Denied(string ship)=>Blocked?"Denied":null;
        public Reply? Forecast;
        public Reply Read(Request r)=>Forecast??Reply.Success("Read");
        public int Reviews;
        public void Review(string id,EditOp[] ops,Reply reply)
        {
            Reviews++;
            reply.EngineeringWarnings=[ops[0].Block??""];
        }
        public void RecordChange(string id,EditOp op) { }
        public bool Blocked;
        public double Supply=10000;
        public Dictionary<int,string> Grid=new();
        public List<string> Sent=new();
        public int Lag;
        public string? Current;
        public int Selections;
        public EditOp[] SelectRemovals(string ship,RemovalSelection selection)
        {
            Selections++;
            return selection.Positions().Select(p=>p.z).Distinct().Where(Grid.ContainsKey)
                .Select(z=>new EditOp { Action="remove",Cell=[0,0,z],ExpectedBlock=Grid[z] }).ToArray();
        }
        public EditStep Check(string ship,EditOp op,string key,ShipRequirements? limits) =>
            op.Action=="remove" ? new() {Status=Grid.GetValueOrDefault(op.Cell[2])==op.ExpectedBlock?"ready":"invalid"} :
            new() { Status=op.Action=="place" && Grid.ContainsKey(op.Cell[2]) ? "invalid" :
                Supply<1000 ? "waiting_materials" : "ready", Cost=1000, Reversible=op.Block!="turret" };
        public EditStep Submit(string ship,EditOp op,string key)
        {
            if (op.Action=="remove") Grid.Remove(op.Cell[2]);
            else Grid[op.Cell[2]]=key;
            Sent.Add(key);
            Supply-=1000;
            return new EditStep { Status="pending" };
        }
        public EditStep Verify(string ship,EditOp op,string key)=>
            new() { Status=Current??(Lag-->0?"pending":"verified"), Charged=1000,Reversible=op.Block!="turret" };
        public EditStep Undo(string ship,EditOp op,string key)
        {
            if (Grid.GetValueOrDefault(op.Cell[2])!=key) return new EditStep { Status="skipped" };
            Grid.Remove(op.Cell[2]);
            return new EditStep { Status="reversed" };
        }
    }

    private static EditOp Place(int z,string key="gun",params string[] dependencies) =>
        new() { Key=key, Cell=[0,1,z], Block="Twin 40mm Mk-H", DependsOn=dependencies };
    private static Request Preview(string id,params EditOp[] ops) => new()
        { Action="preview_edit",Protocol=LiveEdits.Protocol,ShipId="a",OperationId=id,Operations=ops };
    private static Request Commit(Reply p,bool grant=true) => new()
        { Action="apply_edit",Protocol=LiveEdits.Protocol,ShipId="a",OperationId=p.Receipt!.OperationId,PreviewId=p.PreviewId,ConfirmSession=grant };
    private static EditReceipt Inspect(LiveEdits live,string id) =>
        live.Execute(new Request { Action="verify_edit",Protocol=LiveEdits.Protocol,OperationId=id }).Receipt!;
    private static void Pump(LiveEdits live) { for (var i=0;i<14;i++) live.Tick(100); }

    public static void ChangedReadback()
    {
        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        port.Forecast=new Reply { Ok=true,Message="3 provisional findings.",
            DataJson=System.Text.Json.JsonSerializer.Serialize(new { Details=new string('x',3000) }) };
        var draft=Preview("readback",Place(1));
        draft.Detail="summary";
        var preview=engine.Execute(draft);
        var summary=ClientReliabilityChecks.Report(preview);
        Assert(preview.DataJson==null && preview.Message.Contains("3 provisional findings") &&
            summary.GetProperty("engineeringWarnings")[0].GetString()==draft.Operations![0].Block,
            "compact preview hid important findings");
        var details=engine.Execute(new Request { Protocol=LiveEdits.Protocol,Action="verify_edit",
            OperationId="readback",Detail="full" });
        Assert(details.DataJson==port.Forecast.DataJson && details.PreviewId==preview.PreviewId && port.Reviews==1,
            "forecast detail lost or recomputed");
        var submitted=engine.Execute(Commit(preview));
        Assert(submitted.Ok,submitted.Message);
        Pump(engine);
        var poll=new Request { Protocol=LiveEdits.Protocol,Action="verify_edit",OperationId="readback",Detail="full" };
        foreach (var status in new[] {"unknown","partial","pending","reversed"})
        {
            port.Current=status;
            var page=engine.Execute(poll);
            Assert(page.Receipt!.Status=="verified" && page.Receipt.Steps.Single().CurrentStatus==status &&
                page.Message.Contains("readback") && page.Message.Contains("replay"),"fresh "+status+" was hidden behind recorded success");
            var report=ClientReliabilityChecks.Report(page);
            Assert(report.GetProperty("counts").GetProperty("verified").GetInt32()==1 &&
                report.GetProperty("readbackCounts").GetProperty(status).GetInt32()==1 &&
                !report.GetProperty("safeToReplay").GetBoolean() && report.GetProperty("nextAction").GetString()!.Contains("reconcile"),
                "structured response missed changed readback");
        }
        poll.Detail="summary";
        var recorded=engine.Execute(poll);
        Assert(recorded.Display is { LiveReadback:false, ExceptionTotal:0 } &&
            !ClientReliabilityChecks.Report(recorded).TryGetProperty("readbackCounts",out _) &&
            port.Sent.Count==1,"fresh readback overwrote the receipt or submitted changes");
    }

    public static void DetailViews()
    {
        var port=new Port { Supply=1000000 };
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var request=Preview("large",Enumerable.Range(0,462).Select(i=>Place(i,"beam-"+i)).ToArray());
        request.Detail="auto";
        var preview=engine.Execute(request);
        Assert(preview.Ok && preview.Display is {DetailUsed:"summary",Total:462,Returned:0} &&
            preview.Receipt?.Steps.Length==0,"compact preview "+preview.Message);
        Pump(engine);
        request.Detail="full";
        var full=engine.Execute(request);
        Assert(full.PreviewId==preview.PreviewId && full.NextOffset==24,"detail changed preview");
        var poll=new Request { Protocol=LiveEdits.Protocol,Action="verify_edit",OperationId="large",Detail="auto" };
        Reply Compare(string phase)
        {
            poll.Detail="auto";
            var summary=engine.Execute(poll);
            poll.Detail="full";
            var page=engine.Execute(poll);
            Assert(summary.Ok && summary.Display is { DetailUsed:"summary", Total:462 } && summary.Suggested==null &&
                page.Receipt!.Steps.Length>0 && page.Receipt.Total==462,phase+" "+summary.Message);
            SelectionChecks.Compare(phase,summary,page);
            return page;
        }
        Assert(Compare("preview").Suggested?.Length==24,"draft settings");
        var commit=Commit(preview);
        commit.Detail="bogus";
        Assert(!engine.Execute(commit).Ok && port.Sent.Count==0,"invalid mode must not submit");
        commit.Detail="auto";
        Assert(engine.Execute(commit).Display?.Total==462,"apply summary");
        engine.Tick(100);
        Compare("progress");
        for (int i=0;i<500;i++) engine.Tick(100);
        var done=Compare("completion");
        Assert(done.Receipt!.Status=="verified" && done.Display!.LiveReadback && done.NextOffset==16 &&
            port.Sent.Count==462,"readback "+done.Message);
        commit.Detail="exceptions";
        Assert(engine.Execute(commit).Receipt!.Steps.Length==0 && port.Sent.Count==462,"replayed work");
        var receipt=new EditReceipt {OperationId="errors",Status="partial",Steps=Enumerable.Range(0,462)
            .Select(i=>new EditStep {Key="k"+i,Status=i==450?"unknown":i%2==0?"verified":"skipped"}).ToArray()};
        poll.Detail="auto";
        var errors=LiveEdits.GuestView(receipt,poll);
        Assert(errors.Display is { ExceptionTotal:232,Returned:3 } && errors.Message.Contains("Never replay"),"hidden unknown");
        poll.Detail="exceptions";
        var keys=new HashSet<string>();
        do
        {
            var page=LiveEdits.GuestView(receipt,poll);
            if (poll.Offset==0) SelectionChecks.Compare("exceptions",errors,page);
            Assert(page.Ok && page.Receipt!.Steps.All(s=>s.Status!="verified" && keys.Add(s.Key)),"exception paging");
            poll.ViewRevision=page.Display!.ViewRevision;
            if (page.NextOffset==null) break;
            poll.Offset=page.NextOffset.Value;
        } while (true);
        receipt.Steps[0].Status="unknown";
        Assert(keys.Count==232 && !LiveEdits.GuestView(receipt,poll).Ok,"changing view did not restart");
        poll.Offset=0;
        poll.Detail="auto";
        foreach (int count in new[]{15,16,17})
        {
            receipt.Steps=Enumerable.Range(0,count).Select(_=>new EditStep {Status="verified"}).ToArray();
            Assert(LiveEdits.GuestView(receipt,poll).Display!.DetailUsed==(count>16?"summary":"full"),"row limit");
        }
        receipt.Steps=[new EditStep { Status="verified" }];
        using var wire=new MemoryStream();
        Wire.Write(wire,receipt);
        int overhead=(int)wire.Length-4;
        foreach (int extra in new[]{-1,0,1})
        {
            receipt.Steps[0].Message=new string('x',ResultView.InlineBytes-overhead+extra);
            Assert(LiveEdits.GuestView(receipt,poll).Display!.DetailUsed==(extra>0?"summary":"full"),"byte limit");
        }
    }

    // Every target changes after approval, so nothing is sent and every row is an exception.
    public static void AllFailed()
    {
        const int total=40;
        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        for (int i=0;i<total;i++) port.Grid[i]="original-"+i;
        var preview=engine.Execute(new Request { Protocol=LiveEdits.Protocol,Action="preview_edit",ShipId="a",
            OperationId="failed",Remove=new() { Min=[0,0,0],Max=[0,0,total-1],AllBlocks=true },Detail="auto" });
        Assert(preview.Ok && preview.Receipt?.Total==total,preview.Message);
        Pump(engine);
        for (int i=0;i<total;i++) port.Grid[i]="player replacement";
        var commit=Commit(preview);
        commit.EditApproved=true;
        Assert(engine.Execute(commit).Ok,"apply");
        for (int i=0;i<total*2;i++) engine.Tick(100);

        Request Poll(string detail,int offset=0,string? revision=null) => new() { Protocol=LiveEdits.Protocol,
            Action="verify_edit",OperationId="failed",Detail=detail,Offset=offset,ViewRevision=revision };
        var summary=engine.Execute(Poll("auto"));
        Assert(port.Sent.Count==0 && port.Grid.Values.All(v=>v=="player replacement"),"a changed target was edited");
        Assert(summary.Ok && summary.Display is { DetailUsed:"summary",Total:total,ExceptionTotal:total,Returned:3 } &&
            summary.Display.Reasons.Values.Sum()==total && summary.Receipt!.Steps.Length==3 &&
            summary.Receipt.Counts is { Count:1 } counts && counts["skipped"]==total,"failed totals "+summary.Message);
        var report=ClientReliabilityChecks.Report(summary);
        Assert(report.GetProperty("ok").GetBoolean() && report.GetProperty("status").GetString()=="skipped" &&
            report.GetProperty("counts").GetProperty("skipped").GetInt32()==total &&
            report.GetProperty("exceptionTotal").GetInt32()==total,"a successful call hid that every step failed");

        // With no successful rows, both detailed views must return the same complete list.
        string[] Keys(string detail)
        {
            var keys=new List<string>();
            string? revision=null;
            for (int? offset=0;offset!=null;)
            {
                var page=engine.Execute(Poll(detail,offset.Value,revision));
                Assert(page.Ok && page.Receipt!.Steps.Length>0 && page.Receipt.Steps.All(s=>s.Status=="skipped") &&
                    page.Receipt.Counts!["skipped"]==total,detail+" page "+page.Message);
                keys.AddRange(page.Receipt!.Steps.Select(s=>s.Key));
                revision=page.Display!.ViewRevision;
                offset=page.NextOffset;
            }
            Assert(keys.Count==total && keys.Distinct().Count()==total,detail+" lost or repeated a failed step");
            return keys.ToArray();
        }
        Assert(Keys("exceptions").SequenceEqual(Keys("full")) && port.Sent.Count==0,"failed views differ or resubmitted work");
    }

    public static void RemovalBatch()
    {
        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        Request Select(RemovalSelection selector) => new() { Protocol=LiveEdits.Protocol,Action="preview_edit",
            ShipId="a",OperationId="strip",Remove=selector };
        foreach (var bad in new RemovalSelection[] {
            new() { SelectionId="sel",Cells=[[0,1,2]] },new() { SelectionId="sel",Block="metal" },
            new() {Cells=[]}, new(){Cells=[[0,0]]}, new(){Cells=[[0,0,0]],Min=[0,0,0]},
            new(){Min=[0,0,0],Max=[1,1,1]},new(){Min=[0,0,0],Max=[1,1,1],Block=" ",AllBlocks=true},
            new(){Min=[0,0,0],Max=[1,1,1],Block="Metal",AllBlocks=true},
            new(){Min=[0,0,0],Max=[100,100,100],AllBlocks=true},
            new(){Cells=Enumerable.Repeat(new int[3],8193).ToArray()} })
            Assert(!engine.Execute(Select(bad)).Ok,"invalid selector");
        var offer=Select(new() { Min=[0,0,0],Max=[0,0,63],AllBlocks=true });
        offer.RequestHost=true;
        Assert(!engine.Execute(offer).Ok,"guest expansion on host");
        offer.RequestHost=false;
        for (int i=0;i<64;i++) port.Grid[i]="original-"+i;
        var view=engine.Execute(offer);
        Assert(view.Ok && view.Receipt?.Steps.Length==64 && port.Sent.Count==0,"one batch preview");
        Pump(engine);
        port.Grid[1]="player replacement";
        Assert(engine.Execute(offer).PreviewId==view.PreviewId && port.Selections==1,"retry refroze selection");
        Assert(!engine.Execute(Select(new(){Cells=[[0,0,7]]})).Ok,"different selector reused ID");
        var consent=Commit(view);
        Assert(!engine.Execute(consent).Ok && port.Sent.Count==0,"missing removal approval");
        consent.EditApproved=true;
        Assert(engine.Execute(consent).Ok,"apply selection");
        engine.Tick(100);
        var progress=new Request { Action="verify_edit", Protocol=LiveEdits.Protocol, OperationId="strip", Summary=true };
        Assert(engine.Execute(progress).Receipt is { Status:"pending",Steps.Length:0 },"compact pending state");
        for (int i=0;i<70;i++) engine.Tick(100);
        var done=engine.Execute(progress);
        Assert(done.Receipt is { Status:"partial", Steps.Length:1 } && done.Receipt.Steps[0].Status=="skipped"
            && done.Message.Contains("63 verified") && port.Grid.Single().Value=="player replacement","selective conflict");
        var keys=new HashSet<string>();
        progress.Summary=false;
        do
        {
            var slice=engine.Execute(progress);
            Assert(slice.Receipt is { Total:64, Steps.Length:>0 and <=16 } &&
                slice.Receipt.Offset==keys.Count && slice.Receipt.Steps.All(s=>keys.Add(s.Key)),"overlapping readback");
            if (slice.NextOffset==null) break;
            progress.Offset=slice.NextOffset.Value;
        } while(true);
        Assert(keys.Count==64 && engine.Execute(consent).Ok &&
            port.Sent.Distinct().Count()==63 && port.Sent.Count==63 && port.Selections==1,"no duplicate dispatch");
    }

    public static void Combat()
    {
        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        foreach (string action in new[]{"inspect_ai","inspect_aps","inspect_missiles","check_weapons","combat_telemetry","save_blueprint"})
        {
            Assert(LiveEdits.IsLive(action),action);
            var req=new Request { Action=action,ShipId="a",Protocol=LiveEdits.Protocol };
            Assert(engine.Execute(req).Ok==(action!="save_blueprint"),"approval "+action);
            req.Protocol=4;
            Assert(!engine.Execute(req).Ok,"old protocol");
        }
        var save=new Request { Action="save_blueprint",Protocol=LiveEdits.Protocol,ShipId="a",Name="Basalt v2",ConfirmSave=true };
        Assert(engine.Execute(save).Ok,"fresh name");
        save.Name=null;
        Assert(engine.Execute(save).Ok,"save over the current design");
        save.ConfirmSave=false;
        Assert(!engine.Execute(save).Ok,"saving over still needs confirmation");
        save.ConfirmSave=true;
        port.Blocked=true;
        Assert(!engine.Execute(save).Ok,"native denial");
        port.Blocked=false;
        foreach (var n in new[] {"../bad","x.blueprint","NUL","COM1","a/../b","bad ","x:y","","C:\\ship"})
        {
            save.Name=n;
            Assert(!engine.Execute(save).Ok,"reject "+n);
        }
        var parts=CombatRules.Recipe("Variable Thruster(0.25|2),Fins,Fuel,Processor,Turn,APN,Regulator,HE,HE,HE,HE,Body,Fins,Radar",14);
        Assert(parts.Length==14 && parts[0].values[1]==2 && parts.Last().type=="Radar","component order");
        foreach (var s in new[]{"1,2,3","1(),2","1(NaN),2","1(Infinity),2","1(4|),2",",2"})
        {
            bool failed=false;
            try { CombatRules.Recipe(s,2); } catch (ArgumentException) { failed=true; }
            Assert(failed,"bad recipe "+s);
        }
        Assert(CombatRules.CoolersNeeded(2400,6,.15,1,.2)==0,"sufficient cooling");
        Assert(CombatRules.CoolersNeeded(2400,6,.2,1,.2)==2,"round up coolers");
        Assert(CombatRules.Overlap(CombatRules.Ring(3,4),CombatRules.Ring(0,5)),"swept collision");
        Assert(!CombatRules.Overlap(CombatRules.Ring(3,4),CombatRules.Ring(0,7)),"clear deck");
        Assert(CombatRules.Delta(12,25)==13 && CombatRules.Delta(25,1)==1,"counter resets");
        var request=new Request { Action="inspect_aps",Config=new() { ["barrelCount"]="6",["desiredGauge"]="0.03" } };
        using var stream=new MemoryStream();
        Wire.Write(stream,request);
        stream.Position=0;
        Assert(Wire.Read<Request>(stream).Config!["barrelCount"]=="6","settings wire format");
    }

    public static void ReviewedInputs()
    {
        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var op=Place(7);
        op.Settings=new() { ["example"]="original" };
        var preview=Preview("guard",op);
        var result=engine.Execute(preview);
        var read=new Request { Action="verify_edit",Protocol=LiveEdits.Protocol,OperationId="guard" };
        var draft=engine.Execute(read);
        Assert(draft.Message.Contains("Estimated material cost"),"lost preview summary");
        result.Receipt!.Steps[0].Cell![2]=98;
        draft.Suggested![0].Cell[2]=99;
        draft.Suggested[0].Settings!["example"]="changed";
        op.Block="another item";
        var checkedStep=engine.Execute(read).Suggested!.Single();
        Assert(checkedStep.Cell[2]==7 && checkedStep.Settings!["example"]=="original","mutable reviewed data");
        var apply=Commit(result);
        Assert(engine.Execute(apply).EngineeringWarnings?.Single()=="Twin 40mm Mk-H","reviewed apply lost forecast");
        Pump(engine);
        Assert(engine.Execute(apply).Ok && port.Reviews==2 && port.Grid.Keys.Single()==7,"forecast or dispatch repeated");
        var tune=Place(8,"tune","mount");
        tune.Action="configure";
        tune.Block="limiter";
        var ordered=engine.Execute(Preview("order",tune,Place(8,"mount")));
        Assert(ordered.EngineeringWarnings?.Single()=="Twin 40mm Mk-H","forecast ignored dependency order");
    }

    public static void DispatchCadence()
    {
        var port=new Port { Lag=1 };
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var preview=engine.Execute(Preview("cadence",Place(1,"a"),Place(2,"b","a"),Place(3,"c","b")));
        Assert(engine.Execute(Commit(preview)).Ok,"cadence approval");
        engine.Tick(100);
        Assert(port.Sent.Count==1,"one new command per frame");
        engine.Tick(100);
        Assert(port.Sent.Count==1,"wait for pending command");
        engine.Tick(100);
        Assert(port.Sent.Count==2,"release dependency on verification frame");
        engine.Tick(100);
        Assert(port.Sent.Count==3,"third command on next frame");
        engine.Tick(100);
        Assert(Inspect(engine,"cadence").Steps.All(s=>s.Status=="verified"),"all commands verified");
    }

    public static void Collaboration()
    {
        var history=new Port();
        var store=new ReceiptStore(null);
        var live=new LiveEdits(history,store);
        var original=Commit(live.Execute(Preview("built",Place(0))));
        Assert(live.Execute(original).Ok,"original placement");
        Pump(live);
        Assert(live.Execute(new Request { Action="undo_edit",Protocol=LiveEdits.Protocol,
            ShipId="a",OriginalId="built",OperationId="reverse" }).Ok,"undo placement");
        Pump(live);
        Assert(live.Execute(Commit(live.Execute(Preview("inflight",Place(1))))).Ok,"queued placement");
        live.Tick(100);
        Assert(history.Released.Count==0 && history.Sent.Count==2,"unexpected early release");
        history.Actor="next";
        live.Tick(100);
        live.Reset();
        Assert(history.Released.Order().SequenceEqual(history.Sent.Order()),"release each original key once, including pending work");
        Assert(store.Find("inflight")?.Status=="unknown" && store.Find("built")!=null,"actor reset lost receipts");
        live.Execute(original);
        Pump(live);
        Assert(history.Sent.Count==2,"actor reset allowed replay");

        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var preview=engine.Execute(Preview("aa",Place(13,"fore"),Place(-14,"aft"),Place(-13,"child","aft")));
        Assert(preview.Ok && preview.Offer?.ShipId=="a","review");
        port.Grid[-14]="human";
        port.Grid[41]="other";
        Assert(!engine.Execute(Commit(preview,false)).Ok,"unapproved");
        var submit=Commit(preview);
        Assert(engine.Execute(submit).Ok,"first approval");
        Pump(engine);
        var receipt=Inspect(engine,"aa");
        Assert(receipt.Status=="partial" && receipt.Steps.Select(s=>s.Status).SequenceEqual(["verified","skipped","skipped"]),"partial");
        Assert(port.Grid[-14]=="human" && port.Grid[13]=="aa/fore" && port.Grid[41]=="other","preserve unrelated");
        Assert(engine.Execute(submit).Ok && port.Sent.Count==1,"retry");
        submit.ShipId="b";
        Assert(!engine.Execute(submit).Ok,"wrong ship");
        var direct=Preview("other",Place(25));
        direct.ShipId="b"; direct.Action="apply_edit";
        Assert(engine.Execute(direct).PreviewId!=null,"same name, separate approval");
        var safe=Preview("now",Place(26)); safe.Action="apply_edit";
        Assert(engine.Execute(safe).Receipt?.Status=="pending","immediate");
        Pump(engine);
        var risky=Preview("risky",new EditOp { Block="turret",Cell=[1,1,10] }); risky.Action="apply_edit";
        Assert(engine.Execute(risky).PreviewId!=null,"unsafe preview");
        port.Grid[13]="lookalike";
        var undo=new Request { Action="undo_edit",Protocol=LiveEdits.Protocol,ShipId="a",OriginalId="aa",OperationId="undo" };
        Assert(engine.Execute(undo).Ok,"undo");
        Pump(engine);
        Assert(port.Grid[13]=="lookalike","safely skip later edit");
        var replace=Preview("replace",new EditOp { Action="replace",Block="metal",Cell=[0,1,13] });
        var change=Commit(engine.Execute(replace));
        engine.Execute(change); Pump(engine);
        Assert(port.Grid[13]=="lookalike","replacement requires explicit flag");
        replace.OperationId="intentional";
        change=Commit(engine.Execute(replace),false); change.EditApproved=true;
        engine.Execute(change); Pump(engine);
        Assert(port.Grid[13]=="intentional/step-1","intentional replacement");
        port.Blocked=true;
        safe.OperationId="denied";
        Assert(!engine.Execute(safe).Ok,"native rights");
        port.Blocked=false;
        port.Actor="guest";
        safe.OperationId="another";
        Assert(engine.Execute(safe).PreviewId!=null,"actor cannot inherit approval");
        Assert(!engine.Execute(Commit(preview)).Ok || port.Sent.Count==3,"old ID never replays");
    }

    public static void Recovery()
    {
        var port=new Port { Supply=1500,Lag=2 };
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var first=Place(23,"first");
        var essential=Place(7,"urgent"); essential.Priority=5;
        var command=Commit(engine.Execute(Preview("supply",first,essential)));
        engine.Execute(command); engine.Tick(100); engine.Tick(100);
        Assert(Inspect(engine,"supply").Status=="pending" && port.Sent.Single()=="supply/urgent","priority and lag");
        engine.Execute(command); Pump(engine);
        Assert(Inspect(engine,"supply").Status=="waiting_materials" && port.Supply==500,"material queue");
        port.Supply+=500; Thread.Sleep(780); Pump(engine);
        Assert(Inspect(engine,"supply").Status=="verified" && port.Supply==0 && port.Sent.Count==2,"one charge on resume");
        engine.Execute(Commit(engine.Execute(Preview("cancel",Place(30)))));
        Pump(engine);
        engine.Execute(new Request { Protocol=LiveEdits.Protocol,Action="cancel_edit",ShipId="a",OperationId="cancel" });
        port.Supply=4000; Pump(engine);
        Assert(Inspect(engine,"cancel").Status=="cancelled" && port.Sent.Count==2,"cancel unsent");
        var bad=Preview("cycle",Place(4,"a","b"),Place(5,"b","a"),Place(9,"good"));
        engine.Execute(Commit(engine.Execute(bad))); Pump(engine);
        Assert(port.Grid.ContainsKey(9) && !port.Grid.ContainsKey(4),"isolate invalid dependencies");
        var capped=Preview("cap",Place(99)); capped.Budget=400;
        engine.Execute(Commit(engine.Execute(capped))); Pump(engine);
        Assert(!port.Grid.ContainsKey(99) && Inspect(engine,"cap").Status=="skipped","hard budget");
        engine.Execute(Commit(engine.Execute(Preview("revoke",Place(100)))));
        engine.Execute(new Request { Protocol=LiveEdits.Protocol,Action="cancel_edit",ShipId="a",Revoke=true });
        Pump(engine);
        Assert(!port.Grid.ContainsKey(100),"revocation cancels pending");
    }

    public static void Voice()
    {
        var client=new DemoClient();
        var console=new BuilderConsole(client);
        var draft=client.Send(new Request { Action="ship",Target=console.Capture().Target,DesignId="sleek-frigate" });
        var ship=client.Send(new Request { Action="apply",Target=draft.Target,PreviewId=draft.PreviewId }).Ships!.Single().ShipId;
        var req=Preview("voice",Place(13)); req.ShipId=ship;
        var view=client.Send(req);
        var capture=console.Capture();
        Assert(view.PreviewId==capture.Offer?.PreviewId && view.PreviewId!=null,"shared exact preview");
        console.Run("cancel live edit",capture);
        req.OperationId="voice2"; client.Send(req);
        console.Run("approve this ship",capture);
        Assert(console.Capture().ApprovedShipId==null,"stale F8 cannot apply a new edit");
        console.Run("approve this ship",console.Capture());
        Assert(console.Capture().ApprovedShipId==ship,"new approval");
        console.Run("revoke editing",console.Capture());
        Assert(console.Capture().ApprovedShipId==null,"revoke");
    }

    public static void Banner()
    {
        var engine=new LiveEdits(new Port(),new ReceiptStore(null));
        Assert(engine.OfferBanner()==null,"no banner without an offer");
        var local=engine.Execute(Preview("banner",Place(20)));
        string shown=engine.OfferBanner() ?? "";
        Assert(shown.Contains("1 step(s)") && shown.EndsWith("materials."),"banner keeps the plan summary");
        Assert(!shown.Contains("Approve"),"banner omits the approval prompt");
        Assert(local.Offer?.Description==shown+" Approve this ship for this session.","chat and voice keep the prompt");
        Assert(engine.Execute(Commit(local)).Ok && engine.OfferBanner()==null,"banner clears once applied");

        engine=new LiveEdits(new Port(),new ReceiptStore(null));
        var guest=Preview("guest-banner",Place(20)); guest.Requester="guest 2";
        var review=engine.Execute(guest);
        shown=engine.OfferBanner() ?? "";
        Assert(shown.StartsWith("Host review for guest 2 | ") && !shown.Contains("Approve"),"host banner");
        Assert(review.Offer?.Description==shown+" Approve only this proposal as host.","host prompt stays in chat");
    }

    public static void Proposal()
    {
        var port=new Port();
        var engine=new LiveEdits(port,new ReceiptStore(null));
        var guest=Preview("review",Place(20)); guest.Requester="guest 2";
        var review=engine.Execute(guest);
        Assert(review.Offer?.Description.Contains("guest 2")==true,"identify requester");
        var pending=engine.Execute(new Request { Protocol=LiveEdits.Protocol, Action="verify_edit",OperationId="review" });
        Assert(pending.Suggested?.Single().Cell[2]==20,"review exact operations");
        Assert(!engine.Execute(Commit(review,false)).Ok,"guest requires host review");
        Assert(engine.Execute(Commit(review)).Ok,"host approval");
        Pump(engine);
        var direct=Preview("new",Place(21)); direct.Action="apply_edit";
        Assert(engine.Execute(direct).PreviewId!=null,"one proposal must not create an ongoing grant");
        engine.Reset();
        engine.Execute(Commit(engine.Execute(Preview("first",Place(30)))));
        Pump(engine);
        guest.OperationId="review-again"; guest.Operations=[Place(22)];
        var later=engine.Execute(guest);
        Assert(!engine.Execute(Commit(later,false)).Ok,"host grant must not authorize guest");
        var wrong=Preview("different",new EditOp { Block="metal", Cell=[0,0,44], ExpectedRevision="old" });
        engine.Execute(Commit(engine.Execute(wrong))); Pump(engine);
        Assert(Inspect(engine,"different").Status=="skipped","revision pin");
    }
}
