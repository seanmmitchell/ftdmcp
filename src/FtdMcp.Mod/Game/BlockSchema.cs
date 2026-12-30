using System.Globalization;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.DataManagement.Vars;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed class SettingMeta
{
    public string? Default, Type, Units, Note;
    public string[]? Choices;
    public double? Minimum,Maximum;
    public bool ReadOnly;
    internal static SettingMeta Read<T>(Var<T> v)
    {
        var type=typeof(T);
        var meta=new SettingMeta { Type=type.Name,Default=Convert.ToString(v.Initial,CultureInfo.InvariantCulture),
            Choices=type.IsEnum ? Enum.GetNames(type) : type==typeof(bool) ? new[]{"true","false"}:null };
        if (v is VarFloatClamp range) { meta.Minimum=range.Min; meta.Maximum=range.Max; }
        return meta;
    }

    internal void Describe(string key)
    {
        void Range(double min,double max) { Minimum=min; Maximum=max; }
        switch (key)
        {
            case "controllerMode": Choices=new[]{"waterSimple","air"}; Default??="waterSimple"; break;
            case "wirelessChannel": Range(0,9); Note="0 disables the link. Match the receiver channel."; break;
            case "autoControl": Choices=new[]{"On","Off"}; break;
            case "weaponSlotMask": Range(0,31); Note="Bit mask. Keys 1, 2, 3 and 4 use 2, 4, 8 and 16. Set the turret and gun."; break;
            case "pidGain": Range(0,100); break;
            case "pidIntegral": case "pidDerivative": Range(0,250); Units="s"; break;
            case "pidSetPoint": Note="Range and units depend on pidInput. Enable pidOverride to use it."; break;
            case "priority": Range(-500,500); break;
            case "desiredGauge": Range(.018,.5); Units="m"; break;
            case "barrelCount": Range(1,6); break;
            case "dontFireBelow": case "untouchableReserve": case "fractionForAccuracy": Range(0,1); break;
            case "maxFireRatePerMinute": Range(1,2400); Units="rpm"; break;
            case "energyToUse": Range(1.01,200000); break;
            case "idleAzimuth": case "idleElevation": case "idealPitch": case "minApproachAngle": case "maxRetreatAngle": Units="degrees"; break;
            case "firingDelay": case "terrainPredictionTime": Units="s"; break;
            case "stopWithin": case "restartDistance": case "slowdownDistance": case "circleDistance": case "turningCircle":
            case "waterDepthRequired": case "maxAltitude": case "minAltitudeAboveLand": case "minAltitudeAboveWater": case "barrelSpacing": Units="m"; break;
            case "manoeuvre": Note="Installed routine ID, ship, hover, airplane, land or six_axis. Adding routines requires a reviewed preview."; break;
            case "behaviour": Note="Installed routine ID or circle. Adding a routine is not automatically reversible."; break;
            case "externalAddress": ReadOnly=true; break;
            case "shellIndex": Note="Use inspect_aps for the local shell library and feeder ownership."; break;
            case "missileRecipe": Note="Use inspect_missiles to validate this pad and its components."; break;
            case "name": Note="Up to 30 characters without control characters."; break;
            default:
                if (key.EndsWith("Scale",StringComparison.Ordinal) && key!="powerScale")
                    Note="Use manual drive response (autoControl Off).";
                break;
        }
    }
}

internal sealed partial class VesselInspector
{
    private static Reply DescribeBlock(MainConstruct? ship,Request r)
    {
        if (r.Cell!=null && ship==null) return Reply.Fail("Provide shipId for a live cell.");
        Block? b=r.Cell!=null ? Target(Grid(ship!,r.Grid),r.Cell) : null;
        var item=b?.item??Resolve(r.Query??"");
        if (b!=null && !string.IsNullOrEmpty(r.Query) && Resolve(r.Query!).ComponentId.Guid!=item.ComponentId.Guid)
            return Reply.Fail("Block at this cell has changed.");
        string type=item.Code?.ClassName??"";
        var locked=new List<string>();
        var schema=new Dictionary<string,SettingMeta>();
        var current=b==null ? new Dictionary<string,string>() : Settings(b,locked,schema);
        if (b==null)
        {
            void Keys(string names) { foreach (var key in names.Split(' ')) schema[key]=new SettingMeta(); }
            if (item.ExtraSettings.UseCustomName) Keys("name");
            if (type=="VehicleController") Keys("controllerMode");
            if (type=="AIWirelessTransmitter" || type=="AIWirelessReciever" || type=="AIWirelessReceiver") Keys("wirelessChannel");
            if (NativeEditor.CanPlaceDrive(type)) Keys("autoControl powerScale yawScale pitchScale rollScale forwardScale rightScale upScale mainScale yawResponse mainResponse forwardResponse");
            if (type.StartsWith("TurnWheel",StringComparison.Ordinal)) Keys("wheelSteeringAngle");
            if (type is "Hydrofoil" or "AirRudder" or "AirElevator" or "Aileron" or "Rudder" or "ControlSurfacePivot")
                Keys("powerScale yawScale pitchScale rollScale forwardScale rightScale upScale mainScale");
            if (type=="PIDGP") Keys("pidInput pidOutput pidMode pidGain pidIntegral pidDerivative pidSetPoint pidOverride");
            if (type=="AIMainframe") Keys("movement firing manoeuvre behaviour turningCircle waterDepthRequired altReferenceType allowReverse terrainPredictionTime minAltitudeAboveLand minAltitudeAboveWater maxAltitude collisionAvoidance");
            if (type=="AdvCannonFiringPiece") Keys("desiredGauge forceDesiredGauge barrelCount allowBarrelSpin allowRailgunSpin dontFireBelow untouchableReserve invertSpinDirection disableBarrelReciprocation barrelSpacing maxFireRatePerMinute idleAzimuth idleElevation aimingArc energyToUse fractionForAccuracy allowSemiChargedRailFiring weaponSlotMask requiredAccuracy firingDelay");
            if (type=="AdvCannonAmmoIntake") Keys("shellIndex");
            if (type=="Turret360Precision") Keys("rotationSpeedLimit idleAzimuth idleElevation lockAzimuth lockElevation weaponSlotMask requiredAccuracy firingDelay");
        }
        foreach (string key in current.Keys) if (!schema.ContainsKey(key)) schema.Add(key,new SettingMeta());
        foreach (var kv in schema)
        {
            kv.Value.Describe(kv.Key);
            if (b is AdvCannonFiringPiece && kv.Key is "idleAzimuth" or "idleElevation")
            {
                kv.Value.Maximum=kv.Key=="idleAzimuth"?179:90;
                kv.Value.Minimum=-kv.Value.Maximum;
            }
            if (kv.Key=="pidSetPoint" && b is PIDGP pid && pid.Data!=null)
            {
                PIDGP.SetPointRange(pid.Data.InputType.Us,out var min,out var max,out _);
                kv.Value.Minimum=min;
                kv.Value.Maximum=max;
            }
            if (locked.Contains(kv.Key)) kv.Value.ReadOnly=true;
        }
        int diameter=VehicleProfiles.PropellerDiameter(type);
        var rotations=Enumerable.Range(0,item.ExtraSettings.LocalRotationToForward?1:24).Select(i=>
        {
            var q=Quats.IndexToQuaternion(i);
            return new { Index=i,Forward=Vector(q*Vector3.forward),Up=Vector(q*Vector3.up) };
        }).ToArray();
        return Data(b==null?"Catalogue hints only. Use shipId and cell for instance-specific choices, defaults and locks.":
            "Live values are strings. Null metadata means unavailable. Preview the exact operation for permission, support and reversibility.",
            new { Definition=Definition(item), Current=current, Schema=schema, Locks=locked,
                Instance=b==null?null:BlockInfo(b,settings:current,locked:locked), RotationOptions=rotations,
                Orientation=type=="EraArmour"?"outward, attachTo the backing cell":type=="AIWirelessTransmitter"?
                    "connector, attachTo the mainframe or AI bus":"Use local attachment faces and native forward/up axes.",
                DefaultPeakPower=diameter==0?(double?)null:PropellerDraw(PropulsionConstants.BasePropellerForce*diameter*diameter,PropulsionConstants.MaxPowerScale),
                Multiplayer="Host-authoritative. Guests submit preview_edit with requestHost=true. Read back synchronized values on both peers.",
                Validation="All submissions check native locks and placement. Inspect Receipt.Steps[].Reversible. New AI packages and new shell designs need reviewed previews." });
    }
}
