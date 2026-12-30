using System.Globalization;
using BrilliantSkies.Common.Controls;
using BrilliantSkies.Blocks.Ai.Wireless;
using BrilliantSkies.DataManagement.Vars;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    private static readonly HashSet<string> VehicleKeys=new(StringComparer.Ordinal)
    {
        "controllerMode","wirelessChannel","autoControl","powerScale",
        "yawScale","pitchScale","rollScale","forwardScale","rightScale","upScale","mainScale",
        "yawResponse","forwardResponse","mainResponse","wheelSteeringAngle"
    };

    private static bool HasVehicleSettings(Block b) =>
        b is VehicleController or AIWirelessTransmitter or IAiWirelessReceiverBlock or CommonPropulsionBlock || Surface(b)!=null;

    internal static AdvRespondingModule? Surface(Block b) =>
        b is Hydrofoil or AirRudder or AirElevator or Aileron or Rudder or ControlSurfacePivot
            ? ((BlockWithControlAndGovernedVariable)b).Responder : null;

    private static Var<int>? Channel(Block block) => block switch
    {
        AIWirelessTransmitter tx=>tx.Data?.Channel,
        IAiWirelessReceiverBlock rx=>rx.ReceiverData?.Channel,
        _=>null
    };

    private static IEnumerable<KeyValuePair<string,VarFloatClamp>> Scales(AdvRespondingModule? m)
    {
        if (m==null) yield break;
        yield return new("powerScale",m.PowerScale);
        yield return new("yawScale",m.YawScale);
        yield return new("pitchScale",m.PitchScale);
        yield return new("rollScale",m.RollScale);
        yield return new("forwardScale",m.ForwardScale);
        yield return new("rightScale",m.RightScale);
        yield return new("upScale",m.UpScale);
        yield return new("mainScale",m.MainScale);
    }

    internal static Dictionary<string,string> VehicleSettings(Block b,List<string>? locked,Dictionary<string,SettingMeta>? meta=null)
    {
        var settings=new Dictionary<string,string>();
        void Read<T>(string key,Var<T>? variable)
        {
            if (variable==null) return;
            settings[key]=Convert.ToString(variable.Us,CultureInfo.InvariantCulture) ?? "";
            if (meta!=null) meta[key]=SettingMeta.Read(variable);
            if (variable.Locked) locked?.Add(key);
        }
        if (b is VehicleController helm) Read("controllerMode",helm.Data?.Type);
        Read("wirelessChannel",Channel(b));
        if (b is CommonPropulsionBlock drive && drive.Propulsion!=null)
        {
            Read("autoControl",drive.Propulsion.AutomaticControlType);
            Read("yawResponse",drive.Propulsion.YawResponseType);
            Read("forwardResponse",drive.Propulsion.ForwardResponseType);
            Read("mainResponse",drive.Propulsion.MainResponseType);
            if (drive is TurnWheel wheel) Read("wheelSteeringAngle",wheel.TheTurnWheelData?.MaxSteeringAngle);
        }
        foreach (var pair in Scales((b as CommonPropulsionBlock)?.Propulsion??Surface(b))) Read(pair.Key,pair.Value);
        return settings;
    }

    internal static Dictionary<string,float[]> DriveRanges(CommonPropulsionBlock b) =>
        Scales(b.Propulsion).Where(pair=>pair.Value!=null).ToDictionary(pair=>pair.Key,pair=>new[]{pair.Value.Min,pair.Value.Max});

    private static void ConfigureVehicleSettings(Block block,Dictionary<string,string> options,List<Setting> changes)
    {
        if (!options.Keys.Any(VehicleKeys.Contains)) return;
        var drive=block as CommonPropulsionBlock;
        var auto=drive?.Propulsion?.AutomaticControlType;
        bool manual=auto!=null && string.Equals(auto.Us.ToString(),"Off",StringComparison.OrdinalIgnoreCase);
        if (options.TryGetValue("autoControl",out var control))
        {
            if (auto==null || !(string.Equals(control,"Off",StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(control,"On",StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Choose autoControl On or Off on a propulsion block.");
            manual=string.Equals(control,"Off",StringComparison.OrdinalIgnoreCase);
            changes.Add(Choice(auto,control));
        }
        foreach (var pair in options)
        {
            var key=pair.Key;
            if (!VehicleKeys.Contains(key) || key=="autoControl") continue;
            if (key=="controllerMode" && block is VehicleController helm && helm.Data?.Type!=null)
            {
                // VehicleController.InterpretTheseInputs accepts only these two members of the wider enum.
                if (!string.Equals(pair.Value,"air",StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(pair.Value,"waterSimple",StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Use waterSimple or air on a standard vehicle controller.");
                changes.Add(Choice(helm.Data.Type,pair.Value));
            }
            else if (key=="wirelessChannel" && Channel(block) is { } radio)
                changes.Add(Integer(radio,pair.Value,0,9));
            else if (key=="wheelSteeringAngle" && drive is TurnWheel wheel && wheel.TheTurnWheelData?.MaxSteeringAngle is {} angle)
                changes.Add(Number(angle,pair.Value));
            else if (drive?.Propulsion!=null && manual && key is "yawResponse" or "forwardResponse" or "mainResponse")
                changes.Add(Choice(key=="yawResponse"?drive.Propulsion.YawResponseType:
                    key=="forwardResponse"?drive.Propulsion.ForwardResponseType:drive.Propulsion.MainResponseType,pair.Value));
            else if (Scales(drive?.Propulsion??Surface(block)).FirstOrDefault(e=>e.Key==key).Value is { } scale)
            {
                if (key!="powerScale" && drive!=null && !manual)
                    throw new ArgumentException("Set autoControl=Off before assigning manual response axes.");
                changes.Add(Number(scale,pair.Value));
            }
            else throw new ArgumentException($"Setting '{key}' is unavailable on this block.");
        }
    }
}
