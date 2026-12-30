using System.Globalization;
using BrilliantSkies.Core.Widgets;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    internal static bool CanPlaceDrive(string name)=>
        VehicleProfiles.PropellerDiameter(name)>0 || name is "Jet" or "Jet2m" or "HugeJet" or
        "IonThruster" or "HugeIonThruster" or "SizedJet" or "SizedIonThruster" ||
        name.StartsWith("DriveWheel",StringComparison.Ordinal) || name.StartsWith("TurnWheel",StringComparison.Ordinal);

    private static void ValidateInlineDrive(EditOp op, Change c)
    {
        string name=c.Item.Code?.ClassName??"";
        if (op.Action is not ("place" or "replace") ||
            !CanPlaceDrive(name))
            throw new ArgumentException("Inline settings require a powered propeller, jet, ion drive or wheel. Use configure for other components.");
        var requested=op.Settings!;
        c.InlineDriveSettings=requested;
        if (!requested.ContainsKey("powerScale"))
            throw new ArgumentException("Inline drive configuration requires explicit powerScale.");
        foreach(var entry in requested)
        {
            if (!VehicleKeys.Contains(entry.Key) || entry.Key is "controllerMode" or "wirelessChannel" or "wheelSteeringAngle")
                throw new ArgumentException("Use only powerScale, autoControl and propulsion axes at placement.");
            if (entry.Key=="autoControl")
            {
                if (entry.Value is not ("Off" or "On")) throw new ArgumentException("Choose autoControl On or Off.");
                continue;
            }
            if (entry.Key!="powerScale" && (!requested.TryGetValue("autoControl",out var mode) || mode!="Off"))
                throw new ArgumentException("Manual axes require autoControl Off.");
            if (entry.Key.EndsWith("Response",StringComparison.Ordinal))
            {
                if (entry.Value!="Instant") throw new ArgumentException("Use Instant response at first placement.");
                continue;
            }
            double maximum=entry.Key=="powerScale"?PropulsionConstants.MaxPowerScale:1;
            if (!float.TryParse(entry.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) ||
                !(Math.Abs(n)<=maximum) || entry.Key=="powerScale" && n<0)
                throw new ArgumentException("Invalid inline "+entry.Key+". Review the installed range.");
        }
        c.RotationNote+=" Apply drive settings immediately after native placement and verify on a later frame.";
    }

    private static void PlanDefaultPropeller(MainConstruct ship,Change c,double reserve)
    {
        if (!c.Grid.IsMain) return;
        int diameter=VehicleProfiles.PropellerDiameter(c.Item.Code?.ClassName);
        double power=VesselInspector.DefaultPropellerScale(ship,c.Position,diameter,reserve);
        if (power<=0) throw new ArgumentException("No spare engine power. Fit engines first or supply explicit drive settings.");
        var f=Quats.IndexToQuaternion(c.Rotation)*Vector3.forward;
        if (Math.Abs(f.z)>.90)
        {
            double x=c.Cells.Average(p=>p.x)-ship.PartPhysicsRestricted.TotalMassInterface.LCOM.x;
            c.InlineDriveSettings=VesselInspector.ForwardSettings(power,Math.Abs(x)>1.5?-.5*Math.Sign(x*f.z):0,Math.Sign(f.z));
        }
        else c.InlineDriveSettings=new() { ["powerScale"]=VesselInspector.ScaleText(power),["autoControl"]="On" };
        c.RotationNote+=" Automatic propeller power "+VesselInspector.ScaleText(power)+". Use fit_propulsion for simultaneous pair budgeting.";
    }

    // Placement and setup share one native command and one undo record. Never wait for another
    // queue step before setting power. Native variants that initialise later are reported.
    private static void ConfigureInstalledDrive(Change c,EditOp op)
    {
        c.IncompleteDrive=true;
        var block=Current(c);
        if (block is not CommonPropulsionBlock || ReferenceEquals(c.Before,block) ||
            !block.IsAlive || block.IsDeleted || !Matches(c,block) || block.LocalPosition!=c.Position ||
            block.item.ComponentId.Guid!=c.Item.ComponentId.Guid || Quats.QuaternionToIndex(block.LocalRotation)!=c.Rotation)
        {
            c.RotationNote+=" No confirmed new drive instance.";
            return;
        }
        try
        {
            c.Settings=ConfigureChecked(block,c.InlineDriveSettings,true);
            foreach(var setting in c.Settings) if (!setting.IsApplied()) setting.Apply();
            c.IncompleteDrive=!c.Settings.All(s=>s.IsApplied());
            c.RotationNote+=c.IncompleteDrive?" Drive settings did not settle.":" Drive settings applied.";
        }
        catch(Exception e) { c.RotationNote+=" Drive setup incomplete. "+e.Message; }
    }

    private static string DriveEvidence(Change change, EditOp op)
    {
        if (change.After==null || change.InlineDriveSettings==null) return "Drive unavailable.";
        var observed=VehicleSettings(change.After,null);
        return string.Join(", ",change.InlineDriveSettings.Select(p=>p.Key+" requested "+p.Value+" observed "+
            (observed.TryGetValue(p.Key,out var actual)?actual:"unavailable")));
    }

    internal EditStep? RecoverDrive(MainConstruct ship,EditOp op,string key)
    {
        if (!records.TryGetValue(key,out var c) || !c.IncompleteDrive || c.Reversing ||
            !SameGrid(c,ship) || c.After is not CommonPropulsionBlock drive ||
            !ReferenceEquals(Current(c),drive) || !Matches(c,drive) || State(drive)!=c.AfterState ||
            !drive.IsAlive || drive.IsDeleted || drive.LocalPosition!=c.Position ||
            drive.item.ComponentId.Guid!=c.Item.ComponentId.Guid || Quats.QuaternionToIndex(drive.LocalRotation)!=c.Rotation ||
            ReferenceEquals(drive,c.Before) || c.InlineDriveSettings==null) return null;
        CheckAuthority(ship,c.Grid,c.Cells);
        string before=DriveEvidence(c,op);
        ConfigureInstalledDrive(c,op);
        CaptureAfter(c);
        c.LocalAfter=LocalRevision(c);
        c.Frame=Time.frameCount;
        return c.Result(c.IncompleteDrive?"partial":"pending",
            "Retried confirmed missing drive settings once. "+before+". "+DriveEvidence(c,op));
    }
}

internal sealed partial class Designer : IRecoveryPort
{
    EditStep? IRecoveryPort.Recover(string ship,EditOp op,string key,EditStep previous)
    {
        var main=Resolve(ship);
        if (Authority.DeniedForShip(main)!=null || Authority.BriefConflict(main,directory.ActiveBrief(ship),op,previous.Cells)!=null)
            return null;
        return editor.RecoverDrive(main,op,key);
    }
}
