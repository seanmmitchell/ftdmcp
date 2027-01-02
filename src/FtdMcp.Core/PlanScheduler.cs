using System.Diagnostics;
namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
    private const int MaterialRetryMs=750;
    private int lightFrames;
    private long lastFrame;
    private int lastPreviewSweep;
    private int Now()=>clock?.Invoke()??Environment.TickCount;
    private void ExpirePreviews(bool onRequest=false)
    {
        int minutes=LiveOptions.Current.PreviewIdleMinutes;
        if (minutes==0 || drafts.Count==0) return;
        int now=Now();
        if (!onRequest && unchecked((uint)(now-lastPreviewSweep))<1000) return;
        lastPreviewSweep=now;
        // Multiplayer proposals have a separate lifetime managed by ProposalChannel.
        List<string>? expired=null;
        foreach (var draft in drafts.Values)
            if (draft.Requester==null && draft.Receipt.Status=="preview" &&
                unchecked((uint)(now-draft.PreviewTouched))>=minutes*60000)
                (expired??=new List<string>()).Add(draft.Id);
        if (expired!=null) foreach (var id in expired) drafts.Remove(id);
    }

    public void Tick(int milliseconds=0)
    {
        var options=LiveOptions.Current;
        journal.HistoryLimit=options.HistoryLimit;
        long frame=Stopwatch.GetTimestamp();
        double interval=lastFrame==0 ? 0 : (frame-lastFrame)*1000d/Stopwatch.Frequency;
        lastFrame=frame;
        if (milliseconds<=0) milliseconds=options.FrameBudgetMs;
        if (options.AdaptiveBudget && interval>40) milliseconds=Math.Max(1,milliseconds/2);
        if (queue.Count==0 && drafts.Count==0 && grants.Count==0 && uploads.Count==0 &&
            jobs.Count<=options.HistoryLimit) return;
        SyncActor();
        ExpirePreviews();
        if (uploads.Count!=0)
            foreach (var pair in uploads.Where(x=>unchecked((uint)(Environment.TickCount-(int)x.Value.Touched))>300000).ToArray())
                uploads.Remove(pair.Key);
        var elapsed=Stopwatch.StartNew();
        var touched=new HashSet<string>();
        int count=queue.Count;
        foreach (var active in queue) active.Timing?.Observe(interval,active.Pending.Count!=0);
        while (count-->0 && queue.Count>0 && elapsed.ElapsedMilliseconds<milliseconds)
        {
            var b=queue.Dequeue();
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // Never interleave two native commands on a ship during a connectivity pass.
            if (b.Next>now && !b.Cancelled ||
                b.Pending.Count==0 && !b.Cancelled && queue.Any(x=>x.Ship==b.Ship && x.Pending.Count!=0) ||
                !touched.Add(b.Ship))
            {
                queue.Enqueue(b);
                continue;
            }
            long began=Stopwatch.GetTimestamp();
            bool completed=false,saved=false;
            try
            {
                bool changed=b.CancellationDirty;
                b.CancellationDirty=false;
                if (b.Pending.Count>0) changed|=Settle(b,now);
                if (!b.Cancelled && b.Pending.Count==0 && elapsed.ElapsedMilliseconds<milliseconds)
                    changed|=Advance(b,now,elapsed,milliseconds);
                bool waiting=b.Receipt.Steps.Any(Waiting);
                completed=!waiting;
                if (changed || !waiting) Persist(b);
                saved=completed;
                if (waiting) queue.Enqueue(b);
                else if (!b.Activated && !b.Cancelled && b.Policy!=null && b.Receipt.Status=="verified" &&
                    grants.Contains(b.Ship) && port.Denied(b.Ship)==null && port is IAdaptivePort adaptive)
                {
                    b.Activated=true;
                    adaptive.ApproveAdaptive(b.Ship,b.Policy,b.Id);
                }
            }
            catch (Exception ex)
            {
                completed=true;
                foreach (var s in b.Receipt.Steps.Where(Waiting))
                    Set(s,Unsent(s)?"cancelled":"unknown","Stopped. "+ex.Message);
                b.Receipt.Status="unknown";
                try { journal.Save(Snapshot(b.Receipt)); saved=true; } catch { /* Durable reservation prevents replay. */ }
            }
            finally { b.Timing?.Record(began,port,completed); }
            if (completed && b.OriginalKeys!=null) FinishUndo(b,saved);
        }
        if (elapsed.ElapsedMilliseconds<milliseconds && drafts.Count!=0)
        {
            var next=drafts.Values.FirstOrDefault(b=>b.Receipt.Status=="preparing");
            if (next!=null) Preflight(next,Math.Max(1,milliseconds-(int)elapsed.ElapsedMilliseconds));
        }
        if (jobs.Count>options.HistoryLimit) Retire();
        if (port is IAdaptivePort tuner) tuner.AdaptiveTick(this);
        if (!options.AdaptiveBudget) targetGroup=options.MaxGroup;
        else if (count>=0 || touched.Count>0)
        {
            if (interval>50 || elapsed.Elapsed.TotalMilliseconds>milliseconds*1.5)
            {
                targetGroup=Math.Min(options.MaxGroup,Math.Max(2,targetGroup/2));
                lightFrames=0;
            }
            else if (++lightFrames>=4)
            {
                targetGroup=Math.Min(options.MaxGroup,targetGroup+2);
                lightFrames=0;
            }
        }
    }

    private bool Settle(Batch b,long now)
    {
        bool changed=false;
        var steps=b.Receipt.Steps;
        foreach (int i in b.Pending.ToArray())
        {
            EditStep v;
            try { v=port.Verify(b.Ship,b.Ops[i],b.StepId(i)); }
            catch (Exception e) { v=new EditStep { Status="unknown",Message=e.Message }; }
            if (v.Status=="pending")
            {
                if (now-b.Submitted<LiveOptions.Current.VerificationTimeoutMs) continue;
                Set(v,"unknown","Host confirmation timed out. Inspect actual blocks and charges. Never replay.");
            }
            var prior=steps[i];
            v.Group??=prior.Group;
            v.Recovery??=prior.Recovery;
            v.ReportCursor??=prior.ReportCursor;
            if (v.Cost==0) v.Cost=prior.Cost;
            if (v.Status=="partial" && b.Receipt.OriginalId==null && (b.Ops[i].Settings?.Count>0 || b.Ops[i].Action=="place") &&
                b.Attempted.Add(i) && (b.Approved || b.Ops[i].Action=="place" && b.Ops[i].Settings==null) &&
                b.Requester==null && !b.Cancelled && grants.Contains(b.Ship) &&
                port.Denied(b.Ship)==null && port is IRecoveryPort recovery)
            {
                var issue=v.Message;
                EditStep? result;
                try { result=recovery.Recover(b.Ship,b.Ops[i],b.StepId(i),v); }
                catch (Exception e) { result=new EditStep { Status="unknown",Message="Recovery uncertain. "+e.Message }; }
                // A null result means the adapter declined the retry.
                if (result!=null)
                {
                    var intent=b.Ops[i].Settings==null?"automatic drive setup":
                        string.Join(", ",b.Ops[i].Settings!.Select(p=>p.Key+"="+p.Value));
                    v=result;
                    v.ReportCursor=Stamp();
                    v.Recovery="Requested "+intent+". Initial result: "+issue+". Recovery: "+v.Message;
                    if (v.Cost==0) v.Cost=prior.Cost;
                }
            }
            if (v.Status!="pending")
            {
                b.Pending.Remove(i);
                v.Sequence=prior.Sequence;
                if (v.Recovery!=null)
                {
                    v.Recovery+=". "+(v.Status=="verified"?"Verified.":"Inspect the affected block and review the remaining changes.");
                    v.ReportCursor=Stamp();
                }
                if (v.Status=="verified" && b.Receipt.OriginalId==null && port is IEngineeringReview review)
                    review.RecordChange(b.Ship,b.Ops[i]);
            }
            else v.Sequence=prior.Sequence;
            steps[i]=WithKey(v,b.Ops[i]);
            RecordReversal(b,i,v);
            changed=true;
        }
        return changed;
    }

    private bool Advance(Batch b,long now,Stopwatch timer,int budgetMs)
    {
        var steps=b.Receipt.Steps;
        string? stop=b.Requester==null && !grants.Contains(b.Ship)
            ? "Session approval revoked or edit cancelled." : port.Denied(b.Ship);
        if (stop!=null)
        {
            foreach (var s in steps.Where(Unsent)) Set(s,"cancelled",stop);
            return true;
        }
        bool changed=false;
        b.Sleeping=false;
        bool undo=b.Receipt.OriginalId!=null;
        double spent=b.Budget.HasValue
            ? steps.Where(s=>s.Status is "verified" or "partial" or "unknown").Sum(s=>s.Charged??s.Cost)
            : 0;
        // Finish a time-sliced scan even if it takes longer than the retry period.
        // After a dispatch, give newly funded higher-priority steps first refusal.
        if (!b.BudgetYielded && b.MaterialRetryAt!=0 && now>=b.MaterialRetryAt)
        {
            b.ScanAt=0;
            b.MaterialRetryAt=0;
        }
        b.BudgetYielded=false;
        int start=b.ScanAt;
        b.ScanAt=0;
        for (int pos=start;pos<b.Order.Length;pos++)
        {
            int i=b.Order[pos];
            if (!Unsent(steps[i])) continue;
            // Material checks can be expensive even if the status did not change.
            // Resume at the first unchecked root instead of rescanning a blocked prefix.
            if (pos>start && timer.ElapsedMilliseconds>=budgetMs)
            {
                b.ScanAt=pos;
                b.BudgetYielded=true;
                return changed;
            }
            var op=b.Ops[i];
            if (op.Action is not ("place" or "prefab") && !b.Approved)
            {
                Set(steps[i],"skipped","Changes to existing work require editApproved=true.");
                changed=true;
                continue;
            }
            if (!undo)
            {
                var deps=op.DependsOn.Select(k=>steps[b.Index[k]]);
                if (deps.Any(s=>!Waiting(s) && s.Status!="verified"))
                {
                    Set(steps[i],"skipped","A prerequisite was not verified.");
                    changed=true;
                    continue;
                }
                if (deps.Any(Waiting)) continue;
                var previous=steps[i];
                var check=steps[i]=Check(b,i);
                if (spent+check.Cost>b.Budget)
                    Set(check,"skipped","The spending cap would be exceeded.");
                else if ((b.Immediate || previous.Reversible) && !check.Reversible &&
                    check.Status is "ready" or "waiting_materials")
                    Set(check,"skipped","Safe reversal no longer established. Preview again.");
                if (check.Status=="waiting_materials")
                {
                    if (b.MaterialRetryAt==0) b.MaterialRetryAt=now+MaterialRetryMs;
                    changed|=previous.Status!=check.Status;
                    continue;
                }
                if (check.Status!="ready")
                {
                    check.Status="skipped";
                    changed=true;
                    continue;
                }
            }
            // Eligibility can change after the preview, e.g. a later human edit can
            // block reversal of a controller that still depends on its mounting block.
            bool Needed(int n)=>b.UndoDependents?[n]?.Any(j=>steps[j].Status!="reversed")==true;
            if (undo && Needed(i))
            {
                Set(steps[i],"skipped","A dependent change could not be reversed.");
                changed=true;
                continue;
            }
            // Skip the processed prefix next frame. Other submitted group members
            // are skipped by Unsent, and the serial fallback still visits each root.
            b.ScanAt=pos+1;
            if (undo && steps[i].Group!=null)
            {
                var ids=b.Order.Where(n=>steps[n].Group==steps[i].Group).ToArray();
                if (ids.All(n=>Unsent(steps[n]) && !Needed(n)) && port is IGroupUndoPort inv)
                {
                    foreach (int n in ids) steps[n].Status="submitted";
                    if (inv.TryUndoGroup(b.Ship,ids.Select(n=>b.Ops[n]).ToArray(),ids.Select(b.StepId).ToArray(),out var undone))
                    {
                        Accept(b,ids,undone,now);
                        return true;
                    }
                }
                foreach (int n in ids.Where(n=>Unsent(steps[n]) || steps[n].Status=="submitted"))
                    Set(steps[n],"skipped","Shared native undo blocked. Retained the entire group.");
                return true;
            }
            if (!undo && b.Requester==null && targetGroup>1 && op.Action is "place" or "configure" &&
                port is IIndependentEditPort independent && DispatchIndependent(b,pos,spent,now,timer,budgetMs,independent))
                return true;
            int limit=b.GroupLimit>0 ? Math.Min(b.GroupLimit,targetGroup) : targetGroup;
            if (!undo && b.Requester==null && port is ILiveGroupPort groups && op.Action is "remove" or "replace" &&
                op.ExpectedBlock!=null && limit>1)
            {
                var list=new List<int> { i };
                double proposed=spent+steps[i].Cost;
                for (int p=pos+1;p<b.Order.Length && list.Count<limit;p++)
                {
                    if (timer.ElapsedMilliseconds>=budgetMs) break;
                    int n=b.Order[p];
                    var other=b.Ops[n];
                    if (!Unsent(steps[n]) || other.Action!=op.Action || other.Grid!=op.Grid ||
                        other.ExpectedBlock==null || other.DependsOn.Length>0 || other.Settings?.Count>0) break;
                    var next=Check(b,n);
                    if (next.Status!="ready" || (b.Immediate || steps[n].Reversible) && !next.Reversible ||
                        proposed+next.Cost>b.Budget || next.AvailableMaterials<proposed-spent+next.Cost) break;
                    proposed+=next.Cost;
                    steps[n]=next;
                    list.Add(n);
                }
                if (list.Count>1)
                {
                    foreach (int n in list) steps[n].Status="submitted";
                    if (groups.TrySubmitGroup(b.Ship,list.Select(n=>b.Ops[n]).ToArray(),list.Select(b.StepId).ToArray(),
                        out var outcomes,b.Requirements?.MaxPumps))
                    {
                        Accept(b,list.ToArray(),outcomes,now);
                        return true;
                    }
                    foreach (int n in list) steps[n].Status="queued";
                    // Each dispatch waits about a second for FtD's connectivity pass, however many blocks it
                    // holds. Offer half as many on the next frame. Never repeat the search within this one.
                    if (list.Count>2)
                    {
                        b.GroupLimit=(list.Count+1)/2;
                        b.ScanAt=pos;
                        b.BudgetYielded=true;
                        return changed;
                    }
                }
            }
            Set(steps[i],"submitted","Awaiting host confirmation.");
            var outcome=undo ? port.Undo(b.Ship,op,b.StepId(i)) : port.Submit(b.Ship,op,b.StepId(i));
            Accept(b,new[]{i},new[]{outcome},now);
            return true;
        }
        b.ScanAt=0;
        b.Next=b.MaterialRetryAt!=0 ? b.MaterialRetryAt : now+MaterialRetryMs;
        b.MaterialRetryAt=0;
        b.Sleeping=true;
        return changed || b.Receipt.Status!="waiting_materials";
    }

    private void Accept(Batch b,int[] indices,EditStep[] results,long now)
    {
        if (indices.Length!=results.Length) throw new InvalidOperationException("Uncertain native dispatch. Inspect all targets.");
        b.Timing?.Sent(results);
        b.GroupLimit=0;
        b.Submitted=now;
        for(int j=0;j<indices.Length;j++)
        {
            int i=indices[j];
            var result=WithKey(results[j],b.Ops[i]);
            if (result.Cost==0) result.Cost=b.Receipt.Steps[i].Cost;
            result.Group??=b.Receipt.Steps[i].Group;
            result.Sequence=Stamp();
            if (result.Status=="pending") b.Pending.Add(i);
            else if (result.Status=="invalid") result.Status="skipped";
            else if (result.Status is "waiting_materials" or "ready" or "queued")
                Set(result,"unknown","Dispatch started. No automatic resubmission.");
            b.Receipt.Steps[i]=result;
            RecordReversal(b,i,result);
        }
    }
}
