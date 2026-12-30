using System.ComponentModel;
using FtdMcp.Core;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name="move_assembly",ReadOnly=true),Description("Plan translating a box of whole blocks to destination (new minimum corner) on one grid. Keeps native rotations, palette indices and supported settings. Suggests verified copies before guarded removals. Overlap requires allowClearFirst=true and risks losing originals. Review Suggested with preview_edit. No placement here.")]
    public string MoveAssembly(string shipId,int[] min,int[] max,int[] destination,string? grid=null,bool allowClearFirst=false) =>
        Live(new Request {Action="move_assembly",ShipId=shipId,Grid=grid,Min=min,Max=max,Cell=destination,Override=allowClearFirst});

    [McpServerTool(Name="mirror_edit",ReadOnly=true),Description("Plan port/starboard reflections around local x=planeX (whole or half metres). Provide either an inclusive min/max live box, or independent place operations on the specified grid. Uses native mirrored variants, anchor offsets and rotations. Returns only the reflected copy for preview_edit. Occupied targets are refused.")]
    public string MirrorEdit(string shipId,int[]? min=null,int[]? max=null,EditOp[]? operations=null,string? grid=null,double planeX=0)
    {
        try { return Live(new Request {Action="mirror_edit",ShipId=shipId,Grid=grid,Min=min,Max=max,
            Operations=operations,Member=AssemblyPlan.TwicePlane(planeX)}); }
        catch (ArgumentException ex) { return Output(Reply.Fail(ex.Message)); }
    }

    [McpServerTool(Name="replace_assembly",ReadOnly=true),Description("Plan replacing all whole blocks in min/max with one block (name/GUID plus optional rotation and settings) or a named library assembly at destination. Supports differing footprints. No automatic transfer of old settings. Overlap requires allowClearFirst=true and can leave a gap if placement fails. Review Suggested in preview_edit.")]
    public string ReplaceAssembly(string shipId,int[] min,int[] max,int[] destination,string? block=null,string? assembly=null,
        int rotation=0,Dictionary<string,string>? settings=null,string? grid=null,bool allowClearFirst=false) =>
        Live(new Request {Action="replace_assembly",ShipId=shipId,Grid=grid,Min=min,Max=max,Cell=destination,Name=assembly,
            Query=block,Member=rotation,Config=settings,Override=allowClearFirst});

    [McpServerTool(Name="capture_assembly"),Description("Inspect a box of 1–80 complete live blocks with portable settings. To save this subsystem in the local MCP library, confirm its fresh name with the player, then pass confirmSave=true. Only locally authored ships. Never overwrites or modifies the ship.")]
    public string CaptureAssembly(string shipId,int[] min,int[] max,string name,string? grid=null,bool confirmSave=false) =>
        Live(new Request {Action="capture_assembly",ShipId=shipId,Grid=grid,Min=min,Max=max,Name=name,ConfirmSave=confirmSave});

    [McpServerTool(Name="list_assemblies",ReadOnly=true),Description("List names in the local MCP subsystem library from Designer using any live team ship ID. Optional filter by query. Page with NextOffset.")]
    public string ListAssemblies(string shipId,string? query=null,int offset=0) =>
        Live(new Request {Action="list_assemblies",ShipId=shipId,Query=query,Offset=offset});

    [McpServerTool(Name="stamp_assembly",ReadOnly=true),Description("Plan a copy of a named local subsystem at destination (new minimum corner) on an existing grid. Returns Suggested for preview_edit. No placement here.")]
    public string StampAssembly(string shipId,string name,int[] destination,string? grid=null) =>
        Live(new Request {Action="stamp_assembly",ShipId=shipId,Grid=grid,Name=name,Cell=destination});
}
