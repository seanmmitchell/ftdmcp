using System.ComponentModel;
using FtdMcp.Core;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name="configure_vehicle", ReadOnly=true), Description("Preview helm, AI and PID settings for surface_ship, hydrofoil, submarine, aircraft, hovercraft or land. Include tuning={} to propose rebalancing all eligible drives or choose yawAssist 0–1, reservePercent, powerLimit, surfaceScale, wheelSteeringAngle and exclude by grid and cell. Review Suggested with preview_edit. Never changes controls directly.")]
    public string ConfigureVehicle(string shipId,string vehicleProfile,int[]? controllerCell=null,int[]? mainframeCell=null,
        Dictionary<string,string>? settings=null,string? manualController=null,double? targetFreeboard=null,int deckY=0,
        [Description("Optional whole-vehicle drive tuning. Omit to preserve propulsion settings.")] VehicleTune? tuning=null) =>
        Live(new Request { Action="configure_vehicle",ShipId=shipId,Plan=vehicleProfile,Min=controllerCell,
            Cell=mainframeCell,Config=settings,Query=manualController,Budget=targetFreeboard,Length=deckY,Tuning=tuning });

    [McpServerTool(Name="fit_propulsion", ReadOnly=true), Description("Plan mirrored forward boat propellers with first-placement power and yaw, plus tuning of eligible existing drives. Uses the starboard root (2 m lower-left). Checks wash, support, locks and reserve. Review Suggested, preview_edit and apply with editApproved. No installation here.")]
    public string FitPropulsion(string shipId,int[] cell,int diameter=3,int reservePercent=20,double? powerScale=null,
        int centrelineX=0,bool circular=true,
        [Description("Differential steering strength at the outer pair, 0 to 1.")] double yawAssist=.5,
        [Description("Do not retune these drive roots.")] DriveTarget[]? exclude=null) =>
        Live(new Request { Action="fit_propulsion",ShipId=shipId,Cell=cell,Width=diameter,Member=reservePercent,
            Budget=powerScale,Beam=centrelineX,Plan=circular?"circular":"square",
            Tuning=new VehicleTune { YawAssist=yawAssist,ReservePercent=reservePercent,Exclude=exclude??Array.Empty<DriveTarget>() } });
}
