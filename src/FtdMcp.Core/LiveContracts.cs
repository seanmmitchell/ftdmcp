namespace FtdMcp.Core;

public sealed partial class Request
{
    public int Protocol { get; set; }
    public int? TargetCoolingRpm { get; set; }
    public bool ConfirmSave { get; set; }
    public int DurationSeconds { get; set; } = 60;
    public Dictionary<string,string>? Config { get; set; }
    public string? OperationId { get; set; }
    public string? OriginalId { get; set; }
    public EditOp[]? Operations { get; set; }
    public bool EditApproved { get; set; }
    public bool ConfirmSession { get; set; }
    public bool Revoke { get; set; }
    public bool Summary { get; set; }
    public bool RequestHost { get; set; }
    public string? Requester { get; set; }
    public double? Budget { get; set; }
    public string? Query { get; set; }
    public string? Grid { get; set; }
    public string? Revision { get; set; }
    public int[]? Min { get; set; }
    public int[]? Max { get; set; }
    public string? Plan { get; set; }
}

public sealed partial class Reply
{
    // Identifies the attempted request even when there is no receipt from the game.
    public string? AttemptedOperationId { get; set; }
    public string? ModBuild { get; set; }
    public string? ModVersion { get; set; }
    public int Protocol { get; set; }
    public string? DataJson { get; set; }
    public EditOp[]? Suggested { get; set; }
    public EditReceipt? Receipt { get; set; }
    public string? ApprovedShipId { get; set; }
}

public sealed partial class EditOp
{
    public bool IsMainGrid() => string.IsNullOrEmpty(Grid) || Grid=="main";

    internal EditOp Copy()
    {
        var copy=(EditOp)MemberwiseClone();
        copy.Cell=Cell?.ToArray()!;
        copy.AttachTo=AttachTo?.ToArray();
        copy.DependsOn=DependsOn?.ToArray()!;
        copy.Settings=Settings==null ? null : new Dictionary<string,string>(Settings);
        return copy;
    }

    public string Key { get; set; } = "";
    public string Action { get; set; } = "place";
    public string? Block { get; set; }
    public string? Grid { get; set; }
    public int[] Cell { get; set; } = Array.Empty<int>();
    public string Facing { get; set; } = "forward";
    public int? Rotation { get; set; }
    public Dictionary<string,string>? Settings { get; set; }
    public string[] DependsOn { get; set; } = Array.Empty<string>();
    public int Priority { get; set; }
    public string? ExpectedRevision { get; set; }
    public string? ExpectedBlock { get; set; }
    public int? Color { get; set; }
    public string? Orientation { get; set; }
    public int[]? AttachTo { get; set; }
}

public sealed class EditStep
{
    // Shared by the journal writer and the simulation's progress snapshots. Exclude
    // transient ghost meshes and current readback, which never enter a checkpoint.
    internal bool SameProgress(EditStep other) =>
        ReferenceEquals(this,other) || Key==other.Key && Status==other.Status && Message==other.Message &&
        Sequence==other.Sequence && Group==other.Group && Recovery==other.Recovery && ReportCursor==other.ReportCursor &&
        Action==other.Action && Block==other.Block && Grid==other.Grid && Rotation==other.Rotation &&
        Facing==other.Facing && FootprintSize==other.FootprintSize && Revision==other.Revision &&
        Cost==other.Cost && Charged==other.Charged && AvailableMaterials==other.AvailableMaterials &&
        Reversible==other.Reversible && (Cell==other.Cell || Cell!=null && other.Cell!=null &&
            Cell.AsSpan().SequenceEqual(other.Cell));

    public string? Group { get; set; }
    public string? Recovery { get; set; }
    public long Sequence { get; set; }
    public long? ReportCursor { get; set; }
    public string Key { get; set; } = "";
    public string? Action { get; set; }
    public string? Grid { get; set; }
    public string? Block { get; set; }
    public int[]? Cell { get; set; }
    public int? Rotation { get; set; }
    public string? Facing { get; set; }
    public int FootprintSize { get; set; }
    public string Status { get; set; } = "invalid";
    public string? CurrentStatus { get; set; }
    public string? CurrentMessage { get; set; }
    public string Message { get; set; } = "";
    public double Cost { get; set; }
    public double? AvailableMaterials { get; set; }
    public double? Charged { get; set; }
    public int[][] Cells { get; set; } = Array.Empty<int[]>();
    public bool Reversible { get; set; }
    public string? Revision { get; set; }
}

public sealed class EditReceipt
{
    public int Total { get; set; }
    public int Recoveries { get; set; }
    public int Offset { get; set; }
    public Dictionary<string,int>? Counts { get; set; }
    public string OperationId { get; set; } = "";
    public string ShipId { get; set; } = "";
    public string Actor { get; set; } = "";
    public string? Requester { get; set; }
    public string? OriginalId { get; set; }
    public string Status { get; set; } = "";
    public EditStep[] Steps { get; set; } = Array.Empty<EditStep>();
}
