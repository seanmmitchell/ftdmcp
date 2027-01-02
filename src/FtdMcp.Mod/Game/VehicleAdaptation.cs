using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class FleetDirectory
{
    internal readonly Dictionary<string,DrivePolicy> DrivePolicies=new();
}

internal sealed partial class NativeEditor
{
    internal bool VerifiedDrive(string key,Block block) =>
        records.TryGetValue(key,out var change) && change.Confirmed && !change.Reversing &&
        ReferenceEquals(change.After,block) && Applied(change);
}

internal sealed class DrivePolicy
{
    internal sealed class Entry
    {
        public DriveTarget Target=null!;
        public BlockWithPropulsion Block=null!;
        public byte[] Baseline=Array.Empty<byte>(), Last=Array.Empty<byte>();
        public float Power;
        public string? PendingKey;
        public bool Changed=>!Baseline.SequenceEqual(Last);
        public bool Restored(byte[] current)
        {
            if (!Changed || !current.SequenceEqual(Baseline)) return false;
            Last=Baseline;
            return true;
        }
    }

    public readonly List<Entry> Drives=new();
    public AdaptivePlan Plan=null!;
    public readonly AdaptiveReadout View=new();
    public bool Active;
    public float Next;
    private float? lastTime;
    private double lastHeading, turnDegrees, elapsed;
    private bool missedSample;

    // Unwrap each short step before averaging over the much longer tuning interval.
    public void ObserveHeading(float now,double heading)
    {
        if (lastTime is float prior)
        {
            double dt=now-prior;
            // At the maximum approved target (180 deg/s), a second can hide a half turn.
            if (dt<0 || dt>=1) missedSample=true;
            else if (dt>0)
            {
                turnDegrees+=DriveMix.WrappedRate(lastHeading,heading,dt)*dt;
                elapsed+=dt;
            }
        }
        lastTime=now;
        lastHeading=heading;
    }

    public double YawAssist(float now,double heading,bool turning)
    {
        double max=Plan.MaxYawAssist??0;
        if (Plan.TargetTurnRate is not double target) return max;
        ObserveHeading(now,heading);
        double rate=elapsed>0 ? Math.Abs(turnDegrees)/elapsed : double.NaN;
        bool usable=turning && !missedSample && !double.IsNaN(rate) && !double.IsInfinity(rate);
        turnDegrees=elapsed=0;
        missedSample=false;
        return usable ? max*Math.Min(1,target/Math.Max(.01,rate)) : -1;
    }
    public bool Uncertain;
    public string? Signature;
    public string? Pending;
    private Entry[] missing=Array.Empty<Entry>();
    public void Revise()
    {
        View.Revision=Guid.NewGuid().ToString("N");
        View.Compensating=Drives.Count(d=>d.Changed);
        View.Tracked=Drives.Count;
    }
    public void Pause(string reason)
    {
        Active=false;
        View.Status=reason;
    }

    // A verified undo or an exact manual restoration can bring a compensated
    // drive back to its original settings. Never adopt a replacement at this cell.
    public void ReconcileRestored(MainConstruct ship)
    {
        if (Pending!=null) return;
        bool restored=false;
        foreach (var d in Drives)
        {
            if (!d.Changed || !StillAtTarget(ship,d)) continue;
            if (d.Restored(VehicleExport.Capture(d.Block))) restored=true;
        }
        if (!restored) return;
        Revise();
        Pause("Original drive settings restored. Review before reactivating.");
    }

    private static bool StillAtTarget(MainConstruct ship,Entry d)
    {
        try { return ReferenceEquals(Find(ship,d.Target),d.Block); }
        catch (ArgumentException) { return false; } // The entire child grid may be gone.
    }

    // Only retire records after a reviewed save. A failed lookup alone cannot
    // establish loss: a damaged or moved original may still be in the blueprint.
    public Entry[] ReviewMissing(MainConstruct ship,Request? request)
    {
        var lost=Drives.Where(d=>(d.Changed || Uncertain) && !StillAtTarget(ship,d)).ToArray();
        if (lost.Length!=0)
        {
            var originals=new HashSet<Block>(lost.Select(d=>d.Block));
            // Export already visits the whole vehicle. A capped inspection cannot
            // prove absence, so check the native lists directly without copying them.
            bool Present(AllConstruct grid) => grid.AllBasicsRestricted.AliveAndDead.Blocks
                .Any(b=>b!=null && !b.IsDeleted && originals.Contains(b));
            if (Present(ship) || ship.AllBasicsRestricted.AllSubconstructsBelowUs
                .Any(child=>child!=null && !child.Destroyed && Present(child)))
                throw new ArgumentException("An original drive is still on the ship. Repair or restore it before saving.");
        }
        if (!lost.SequenceEqual(missing))
        {
            missing=lost;
            Revise();
            Pause(lost.Length==0 ? "Drive identities restored. Review before reactivating." :
                "Missing drives require review before saving. No settings were transferred.");
        }
        if (lost.Length!=0 && (request?.ConfirmSave!=true || request.PromoteTuning ||
            request.TuningRevision!=View.Revision))
        {
            string cells=string.Join(", ",lost.Select(d=>d.Target.Grid+" ["+string.Join(",",d.Target.Cell)+"]"));
            throw new ArgumentException("Missing original drives at "+cells+". No file saved. Review these roots before " +
                "retiring their tuning records. To confirm, save without promotion using tuningRevision="+View.Revision+".");
        }
        if (lost.Length==0 && request?.PromoteTuning!=true && !string.IsNullOrEmpty(request?.TuningRevision))
            throw new ArgumentException("No missing drives to retire. Review the current tuning before saving.");
        return lost;
    }

    public void CommitRetirement(Entry[] reviewed)
    {
        if (reviewed.Length==0) return;
        foreach (var d in reviewed) Drives.Remove(d);
        missing=Array.Empty<Entry>();
        Revise();
        Pause("Retired missing drive records. Remaining baselines retained. Review before reactivating.");
    }

    public static Block? Find(MainConstruct ship,DriveTarget target)
    {
        var p=target.Cell;
        var b=VesselInspector.Grid(ship,target.Grid).AllBasicsRestricted.GetAliveBlockViaLocalPosition(p[0],p[1],p[2]);
        return b!=null && b.LocalPosition.x==p[0] && b.LocalPosition.y==p[1] && b.LocalPosition.z==p[2]?b:null;
    }
}

internal sealed partial class Designer : IAdaptivePort
{
    void IAdaptivePort.ValidateAdaptive(string ship,AdaptivePlan plan,EditOp[] operations)
    {
        plan.Validate();
        var main=Resolve(ship);
        var brief=directory.ActiveBrief(ship);
        if (brief?.VehicleProfile!=null && !string.Equals(brief.VehicleProfile,plan.Profile,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Adaptive profile differs from the design brief.");
        if (directory.DrivePolicies.TryGetValue(ship,out var prior))
        {
            prior.ReconcileRestored(main);
            if (prior.Pending!=null || prior.Uncertain || prior.Drives.Any(d=>d.Changed))
                throw new ArgumentException("Promote or restore the current temporary tuning before replacing its plan.");
        }
        foreach(var target in plan.Drives)
        {
            if (brief?.LockedDrives?.Any(d=>d.At(target.Grid,target.Cell))==true)
                throw new ArgumentException("Adaptive plan includes a locked drive.");
            var matches=operations.Select((op,i)=>(op,i)).Where(e=>e.op.Cell!=null && target.At(e.op.Grid,e.op.Cell)).ToArray();
            if (matches.Length>1) throw new ArgumentException("Use a single inline or configuration operation per adaptive target.");
            var current=DrivePolicy.Find(main,target);
            if (target.ExpectedBlock!=null && (current==null || target.ExpectedBlock!=NativeEditor.AssemblyRevision(current)))
                throw new ArgumentException("Adaptive drive has changed.");
            if (matches.Length==1)
            {
                var (op,i)=matches[0];
                if (op.Action is not ("configure" or "place" or "replace"))
                    throw new ArgumentException("Only place, replace or configure can establish an adaptive drive.");
                if (op.Action!="place" && current!=null)
                    op.ExpectedBlock??=NativeEditor.AssemblyRevision(current);
                if (op.Action=="configure" && current is not BlockWithPropulsion)
                    throw new ArgumentException("The adaptive cell must be a powered drive.");
                if (op.Action!="configure" && !NativeEditor.CanPlaceDrive(VesselInspector.Resolve(op.Block??"").Code?.ClassName??""))
                    throw new ArgumentException("Use a supported powered drive for adaptation.");
                target.ExpectedBlock="@"+(string.IsNullOrEmpty(op.Key)?"step-"+(i+1):op.Key);
            }
            else
            {
                if (current is not BlockWithPropulsion) throw new ArgumentException("Use the root of an installed or planned drive.");
                target.ExpectedBlock=NativeEditor.AssemblyRevision(current);
            }
        }
    }

    void IAdaptivePort.DescribeTuning(string ship,Reply reply)
    {
        if (!directory.DrivePolicies.TryGetValue(ship,out var state)) return;
        var v=state.View;
        reply.TuningState=new AdaptiveReadout { Revision=v.Revision,Profile=v.Profile,Status=v.Status,
            OperationId=v.OperationId,Tracked=v.Tracked,Compensating=v.Compensating };
    }

    void IAdaptivePort.ApproveAdaptive(string ship,AdaptivePlan plan,string? operationId)
    {
        var state=new DrivePolicy { Plan=plan };
        state.View.Profile=plan.Profile;
        directory.DrivePolicies[ship]=state;
        try
        {
            var main=Resolve(ship);
            foreach(var target in plan.Drives)
            {
                string tag=target.ExpectedBlock??"";
                if (DrivePolicy.Find(main,target) is not BlockWithPropulsion block ||
                    !(tag.StartsWith("@")?editor.VerifiedDrive(operationId+"/"+tag.Substring(1),block):
                        tag==NativeEditor.AssemblyRevision(block)))
                    throw new ArgumentException("Drive changed before activation. Review the new layout.");
                var module=block.Propulsion;
                if (module==null || module.PowerScale.Locked || module.PowerScale.Us<=0)
                    throw new ArgumentException("Cannot adapt a disabled, reversed or locked drive.");
                var snapshot=VehicleExport.Capture(block);
                state.Drives.Add(new DrivePolicy.Entry { Target=target,Block=block,Power=module.PowerScale.Us,
                    Baseline=snapshot,Last=snapshot });
            }
            state.Revise();
            state.Active=true;
            state.Next=Time.time+plan.SampleSeconds;
            if (plan.TargetTurnRate.HasValue) state.ObserveHeading(Time.time,main.Yaw);
            state.View.Status="Monitoring approved drives.";
        }
        catch(Exception e) { state.Pause("Activation paused. "+e.Message); }
    }

    void IAdaptivePort.AdaptiveEnd(string? ship)
    {
        foreach(var pair in directory.DrivePolicies)
            if (ship==null || pair.Key==ship) pair.Value.Pause("Plan stopped. Existing settings retained.");
    }

    void IAdaptivePort.AdaptiveTick(LiveEdits live)
    {
        if (directory.DrivePolicies.Count==0) return;
        float now=Time.time;
        foreach(var pair in directory.DrivePolicies.ToArray())
        {
            var s=pair.Value;
            if ((!s.Active && s.Pending==null) || now<s.Next && s.Pending==null) continue;
            try
            {
                if (s.Pending!=null)
                {
                    var answer=live.Execute(new Request { Action="verify_edit",OperationId=s.Pending,Protocol=LiveEdits.Protocol });
                    if (answer.Receipt?.Status is "pending" or "waiting_materials") continue;
                    bool ok=answer.Receipt?.Status=="verified";
                    foreach (var d in s.Drives.Where(d=>d.PendingKey!=null))
                    {
                        if (editor.VerifiedDrive(s.Pending+"/"+d.PendingKey,d.Block)) d.Last=VehicleExport.Capture(d.Block);
                        else
                        {
                            ok=false;
                            if (!VehicleExport.Capture(d.Block).SequenceEqual(d.Last)) s.Uncertain=true;
                        }
                        d.PendingKey=null;
                    }
                    s.Pending=null;
                    s.Revise();
                    if (!ok) s.Pause("Adjustment incomplete. Review the last operation before continuing.");
                    else if (s.Active) s.View.Status="Adjustment verified. Direct game saves may include temporary settings.";
                    return;
                }
                if (!live.IsIdleAndApproved(pair.Key)) continue;
                var main=Resolve(pair.Key);
                s.Next=now+s.Plan.SampleSeconds;
                if (Authority.DeniedForShip(main) is string denied) { s.View.Status=denied; s.Signature=null; continue; }
                Tune(live,pair.Key,main,s,now);
            }
            catch(Exception e)
            {
                if (s.Pending!=null) s.Uncertain=true;
                s.Pending=null;
                s.Pause("Adaptive tuning paused. "+e.Message);
            }
            return;
        }
    }

    private void Tune(LiveEdits live,string id,MainConstruct main,DrivePolicy state,float now)
    {
        var policy=state.Plan;
        var brief=directory.ActiveBrief(id);
        if (brief?.VehicleProfile!=null && !string.Equals(policy.Profile,brief.VehicleProfile,StringComparison.OrdinalIgnoreCase))
        { state.Pause("Vehicle profile changed."); return; }
        var available=new List<(DrivePolicy.Entry saved,VesselInspector.Drive drive)>();
        foreach(var d in state.Drives)
        {
            var current=DrivePolicy.Find(main,d.Target);
            if (current==null) continue;
            if (!ReferenceEquals(current,d.Block) || !VehicleExport.Capture(d.Block).SequenceEqual(d.Last) ||
                brief?.LockedDrives?.Any(x=>x.At(d.Target.Grid,d.Target.Cell))==true)
            { state.Pause("Drive edited, replaced or locked. Reassess before continuing."); return; }
            available.Add((d,new VesselInspector.Drive(d.Block,main)));
        }
        if (available.Count==0) { state.View.Status="No approved drives available."; return; }
        var center=main.PartPhysicsRestricted.TotalMassInterface.LCOM;
        double headroom=VesselInspector.DriveHeadroom(main,Math.Max(policy.ReservePercent,brief?.MinimumPowerReservePercent??0));
        double capacity=headroom+available.Sum(d=>d.drive.Draw(d.drive.Power));
        double factor=DriveMix.BudgetFactor(capacity,policy.MinPowerFraction,policy.MaxPowerFraction,
            x=>available.Sum(d=>d.drive.Draw(Math.Min(d.saved.Block.Propulsion.PowerScale.Max,x*d.saved.Power))));
        bool turning=main.AdvStimuliiRestricted.GetLast(BrilliantSkies.Common.Controls.AdvStimulii.enumStimulus.left) ||
            main.AdvStimuliiRestricted.GetLast(BrilliantSkies.Common.Controls.AdvStimulii.enumStimulus.right);
        double yaw=state.YawAssist(now,main.Yaw,turning);
        var signature=$"{main.AllBasicsRestricted.GetNumberAliveBlocks()}:{available.Count}:{Math.Round(center.x,1)}:{Math.Round(center.z,1)}:{Math.Round(factor,1)}";
        if (signature!=state.Signature)
        {
            state.Signature=signature;
            state.View.Status="Waiting for stable load and drive geometry.";
            return;
        }
        var ops=new List<EditOp>();
        var issues=new List<string>();
        var levers=available.Where(x=>x.drive.Direction!=0).Select(x=>x.drive.Lever).ToArray();
        foreach (var (saved,d) in available)
        {
            var m=d.Unit.Propulsion;
            var target=new Dictionary<string,string>();
            double wanted=Math.Min(m.PowerScale.Max,factor*saved.Power);
            if (Math.Abs(wanted-d.Power)>.015) target["powerScale"]=VesselInspector.ScaleText(wanted);
            if (policy.MaxYawAssist.HasValue && yaw>=0 && d.Direction!=0 && d.Unit is not DriveWheel &&
                m.AutomaticControlType.Us.ToString()=="Off" && levers.Length>0)
            {
                double value=DriveMix.Yaw(d.Lever,levers.Max(v=>Math.Abs(v)),yaw,VesselInspector.Stack(levers,d.Lever));
                if (Math.Abs(value-m.YawScale.Us)>.025) target["yawScale"]=VesselInspector.ScaleText(value);
            }
            if (target.Count==0) continue;
            int n=ops.Count;
            VesselInspector.AddDriveChange(d.Unit,target,ops,issues);
            if (ops.Count>n) saved.PendingKey=ops[n].Key;
            if (ops.Count==8) break;
        }
        if (ops.Count==0)
        {
            state.View.Status=issues.Count>0?issues[0]:headroom<-.01?"Insufficient reserve within approved limits.":"Monitoring. Settings within limits.";
            return;
        }
        string opId="adapt-"+Guid.NewGuid().ToString("N");
        var response=live.Execute(new Request { Action="apply_edit",Protocol=LiveEdits.Protocol,ShipId=id,
            OperationId=opId,EditApproved=true,Operations=ops.ToArray() });
        state.View.OperationId=opId;
        if (!response.Ok || response.Receipt?.Status!="pending")
        { state.Pause("Review the suggested adjustment. "+response.Message); return; }
        state.Pending=opId;
        state.View.Status="Verifying approved adjustments.";
    }
}
