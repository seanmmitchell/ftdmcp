using System.ComponentModel;
using FtdMcp.Core;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name="inspect_selection",ReadOnly=true),Description("Inspect frozen membership and current exceptions. Also pages a plan or list omitted from a large reply, using the SelectionId in Truncation. Request a sample or page detail=full or exceptions with NextOffset. Never adds new matches.")]
    public string InspectSelection(string shipId,string selectionId,int offset=0,int? sample=null,string? detail=null,string? viewRevision=null) =>
        SavedResults.Owns(selectionId)?Output(SavedResults.Current.Page(shipId,selectionId,offset,sample,detail,viewRevision)):
        Live(new Request { Action="inspect_selection",ShipId=shipId,SelectionId=selectionId,Sample=sample,
            Offset=offset,Detail=detail??(offset>0 || sample!=null?"full":"auto"),ViewRevision=viewRevision });

    [McpServerTool(Name="refine_selection"),Description("Create a new frozen set. Supply filter or combine with otherSelectionId by union, intersection or subtract. Originals remain available. No ship edits.")]
    public string RefineSelection(string shipId,string selectionId,string mode="filter",SelectionFilter? filter=null,
        string? otherSelectionId=null,string? detail=null) =>
        SavedResults.Owns(selectionId) || SavedResults.Owns(otherSelectionId)?Output(SavedResults.Unsupported()):
        Live(new Request { Action="refine_selection",ShipId=shipId,SelectionId=selectionId,Plan=mode,
            OtherSelectionId=otherSelectionId,Filter=filter,Detail=detail??"auto" });

    [McpServerTool(Name="release_selection"),Description("Free this selection from session storage. Derived selections, reviewed previews and submitted operations remain intact.")]
    public string ReleaseSelection(string shipId,string selectionId) =>
        SavedResults.Owns(selectionId)?Output(SavedResults.Current.Release(shipId,selectionId)?
            Reply.Success("Saved list released. Reviewed previews remain available."):SavedResults.Missing()):
        Live(new Request { Action="release_selection",ShipId=shipId,SelectionId=selectionId });
}
