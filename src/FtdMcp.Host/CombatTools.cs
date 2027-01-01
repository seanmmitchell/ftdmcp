using System.ComponentModel;
using FtdMcp.Core;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name="inspect_missiles", ReadOnly=true), Description("Inspect missile controllers, pad membership, loaded tubes, tail-to-nose components, parameters and warnings. Supply a controller or pad cell and grid to target it. catalog=true lists installed component IDs. Optional recipe is comma-separated IDs or exact names, with optional positional parameters like 3(0.5|2),7,8. Select a single pad or a controller and optionally slots and size to target matching pads. Returns validated Suggested steps for preview_edit. Page by offset.")]
    public string InspectMissiles(string shipId,int[]? cell=null,string? grid=null,string? recipe=null,
        int? slots=null,string? size=null,bool catalog=false,int offset=0) =>
        Live(new Request { Action="inspect_missiles", ShipId=shipId, Cell=cell, Grid=grid, Query=recipe, Name=size,
            Plan=catalog ? "catalog" : null, Config=slots.HasValue ? new() { ["slots"]=slots.Value.ToString() } : null, Offset=offset });

    [McpServerTool(Name="inspect_aps", ReadOnly=true), Description("Inspect APS guns, caliber, physical barrel, cooling, recoil, loaders, clips, intakes and ship shell library. Target firing piece by grid and cell. Optional settings are strings e.g. desiredGauge (metres), forceDesiredGauge, barrelCount, allowBarrelSpin, barrelSpacing, maxFireRatePerMinute, shellIndex to assign a ship round to linked feeders. Use newShellName with shellModules (comma-separated nose to base) separately to design ammunition. Returns Suggested for preview_edit. Pass targetCoolingRpm separately for physical cooler placement suggestions on the current gun. Page components by offset.")]
    public string InspectAps(string shipId,int[]? cell=null,string? grid=null,Dictionary<string,string>? settings=null,int offset=0,int? targetCoolingRpm=null) =>
        Live(new Request { Action="inspect_aps", TargetCoolingRpm=targetCoolingRpm, ShipId=shipId, Cell=cell, Grid=grid, Config=settings, Offset=offset });

    [McpServerTool(Name="inspect_ai", ReadOnly=true), Description("Inspect mainframe routines, sensors, controllers, pathfinding and turn warnings. Supply one mainframe cell and grid plus optional string settings for preview_edit suggestions. Keys include movement, firing, manoeuvre, behaviour, circleDistance, preferredSide, turningCircle, waterDepthRequired, altReferenceType, allowReverse, stopWithin. Select installed routine IDs or ship and circle.")]
    public string InspectAi(string shipId,int[]? cell=null,string? grid=null,Dictionary<string,string>? settings=null,int offset=0) =>
        Live(new Request { Action="inspect_ai", ShipId=shipId, Cell=cell, Grid=grid, Config=settings, Offset=offset });

    [McpServerTool(Name="check_weapons", ReadOnly=true), Description("Check turret swept clearance against the parent grid, APS feed and cooling connections, missile exits and weapon control. Optionally supply proposed place, replace, rotate or remove operations on existing grids for a geometric preflight. Repeat after FtD rebuilds the networks. Page findings by offset.")]
    public string CheckWeapons(string shipId, EditOp[]? operations=null,int offset=0) =>
        Live(new Request { Action="check_weapons", ShipId=shipId, Operations=operations, Offset=offset });

    [McpServerTool(Name="combat_telemetry"), Description("Observe a Designer combat trial without firing or taking control. mode=start starts a fresh 1-300 game-second window, read polls totals and time samples, stop freezes results, reset clears them. Optional cell and grid isolate an APS gun or missile controller. Use offset for sample history.")]
    public string CombatTelemetry(string shipId,string mode="read",int durationSeconds=60,int[]? cell=null,string? grid=null,int offset=0) =>
        Live(new Request { Action="combat_telemetry", ShipId=shipId, Plan=mode, DurationSeconds=durationSeconds, Cell=cell, Grid=grid, Offset=offset });

    [McpServerTool(Name="save_blueprint",Destructive=true), Description("Save a locally authored Designer vehicle. Omit name to save over its current design, which is the normal choice. FtD raises the design's version and keeps the previous file as a backup. Refuses to replace a different or newer design. Pass a fresh name only for the first save of a new ship or when the player wants a separate copy. Set confirmSave=true only when the player asked to save. Checks native file readback and total block count. List blueprints after uncertain replies.")]
    public string SaveBlueprint(string shipId,string? name=null,bool confirmSave=false,bool promoteTuning=false,string? tuningRevision=null) =>
        Live(new Request { Action="save_blueprint", ShipId=shipId, Name=name, ConfirmSave=confirmSave,
            PromoteTuning=promoteTuning, TuningRevision=tuningRevision });
}
