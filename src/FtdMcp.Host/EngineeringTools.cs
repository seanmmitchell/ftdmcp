using System.ComponentModel;
using FtdMcp.Core;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name="describe_block",ReadOnly=true),Description("Discover native settings, ranges, choices, attachments and supported rotations. Pass block GUID/exact name for a definition or shipId, grid, cell for current values, defaults, locks, orientation and local revision. Use before configuring unfamiliar blocks.")]
    public string DescribeBlock(string? block=null,string? shipId=null,int[]? cell=null,string? grid=null) =>
        Live(new Request { Action="describe_block", ShipId=shipId, Query=block, Cell=cell, Grid=grid });

    [McpServerTool(Name="design_brief"),Description("Read a ship's brief, set a complete replacement, clear it, copy from sourceShipId or load from a locally saved blueprint fileId. Use mode read/set/clear/copy/load. Limits constrain main-grid length, beam and pumps. clearCells reserve passages. Other goals are advisory. Save a new blueprint to persist the brief.")]
    public string DesignBrief(string shipId,string mode="read",DesignBrief? brief=null,string? fileId=null,string? sourceShipId=null) =>
        Live(new Request { Action="design_brief",ShipId=shipId,Plan=mode,Brief=brief,Query=fileId,Target=sourceShipId });

    [McpServerTool(Name="inspect_damage",ReadOnly=true),Description("Page live damage, destroyed blocks and scheduled repairs across hull and child grids. Optional snapshotId from restore_design distinguishes missing blocks from known edits. Filter by grid or query. Use inspect_selection for large results. Refresh after combat.")]
    public string InspectDamage(string shipId,string? snapshotId=null,string? grid=null,string? query=null,int offset=0,string? detail=null) =>
        Live(new Request { Action="inspect_damage",Detail=detail??(offset>0?"full":"auto"),ShipId=shipId,SnapshotId=snapshotId,Grid=grid,Query=query,Offset=offset });

    [McpServerTool(Name="assess_repair",ReadOnly=true),Description("Assess repair bots, queued repairs, damage by system, estimated material exposure, access and observed health recovery. Call again after several simulation seconds for a rate. Never fires or moves the ship.")]
    public string AssessRepair(string shipId) => Live(new Request { Action="assess_repair",ShipId=shipId });

    [McpServerTool(Name="restore_design"),Description("Capture an approved in-session grid baseline with mode=capture and confirmSnapshot=true. Use mode=plan with that snapshotId to review losses and get Suggested placements for missing simple structures. Excludes confirmed removals, occupied cells, destroyed native repair targets, custom components and replacements. Review each missing_unknown, then preview_edit. No live changes.")]
    public string RestoreDesign(string shipId,string mode="plan",string? snapshotId=null,string? grid=null,bool confirmSnapshot=false,int offset=0) =>
        Live(new Request { Action="restore_design",ShipId=shipId,Plan=mode,SnapshotId=snapshotId,Grid=grid,ConfirmSnapshot=confirmSnapshot,Offset=offset });

    [McpServerTool(Name="watch_ship",ReadOnly=true),Description("Poll a compact change report for power, health, AI links, flooding, supplies, pose and movement. Pass the last revision for changed values only. Use inspect_region for block diffs.")]
    public string WatchShip(string shipId,string? revision=null) =>
        Live(new Request { Action="watch_ship",ShipId=shipId,Revision=revision });

    [McpServerTool(Name="commission_ship",ReadOnly=true),Description("Passive commissioning and sea trials. Check manual and AI controls, missing connections, damage, steering, projected reserve and trim against the design brief. Use mode=baseline or compare and poll read after ten stable simulation seconds. No helm takeover or firing.")]
    public string CommissionShip(string shipId,string mode="read",
        [Description("Trial profile, defaulting to the active design brief. Use the same profile as configure_vehicle.")] string? vehicleProfile=null) =>
        Live(new Request { Action="commission_ship",ShipId=shipId,Plan=mode,Query=vehicleProfile });
}
