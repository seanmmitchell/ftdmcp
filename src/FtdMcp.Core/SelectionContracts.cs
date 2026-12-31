namespace FtdMcp.Core;

public sealed partial class Request
{
    // Null retains the original protocol 7 behavior for old companions and native clients.
    public string? Detail { get; set; }
    public string? ViewRevision { get; set; }
    public string? SelectionId { get; set; }
    public string? OtherSelectionId { get; set; }
    public SelectionFilter? Filter { get; set; }
    public int? Sample { get; set; }
}

public sealed partial class Reply
{
    public SelectionInfo? Selection { get; set; }
    public ResultView? Display { get; set; }
}

public sealed class SelectionBox
{
    public int[] Min { get; set; }=Array.Empty<int>();
    public int[] Max { get; set; }=Array.Empty<int>();
}

public sealed class SelectionFilter
{
    public SelectionBox? Bounds { get; set; }
    public SelectionBox[]? Exclude { get; set; }
    public bool FullyContained { get; set; }
    public string? Grid { get; set; }
    public string? Kind { get; set; }
    public string? Block { get; set; }
    public string? Material { get; set; }
    public bool? Structural { get; set; }
    public int? Rotation { get; set; }
    public double? MinimumHealthPercent { get; set; }
    public bool ExcludeProtected { get; set; }
    public bool ValidOnly { get; set; }
}

public sealed class SelectionInfo
{
    public string SelectionId { get; set; }="";
    public string ShipId { get; set; }="";
    public string Kind { get; set; }="";
    public string Grid { get; set; }="";
    public string Source { get; set; }="";
    public string? Revision { get; set; }
    public long ExpiresAtUnixMs { get; set; }
    public int Count { get; set; }
    public int OccupiedCells { get; set; }
    public int[]? Min { get; set; }
    public int[]? Max { get; set; }
    public double? EstimatedMass { get; set; }
    public Dictionary<string,int> ByMaterial { get; set; }=new();
    public Dictionary<string,int> ByKind { get; set; }=new();
    public int Protected { get; set; }
    public int Changed { get; set; }
    public int Stale { get; set; }
    public int Unavailable { get; set; }
}

public sealed class ResultView
{
    public const int InlineBytes=16384;
    public string DetailUsed { get; set; }="";
    public string ReadTool { get; set; }="";
    public int Total { get; set; }
    public int Returned { get; set; }
    public bool DetailsOmitted => Returned<Total;
    public string? ViewRevision { get; set; }
    public int ExceptionTotal { get; set; }
    public Dictionary<string,int> Reasons { get; set; }=new();
    public Dictionary<string,int>? Actions { get; set; }
    public int? Eligible { get; set; }
    public int? Blocked { get; set; }
    public int? Reversible { get; set; }
    public int? Irreversible { get; set; }
    public double? Cost { get; set; }
    public double? Budget { get; set; }
    public bool? RequiresEditApproval { get; set; }
    public bool LiveReadback { get; set; }

    public static bool Supported(string? mode) => mode is null or "auto" or "full" or "summary" or "exceptions";
    public static string PageRevision(IEnumerable<string> rows)
    {
        // Only a change detector for paging. Never use as permission or target identity.
        ulong value=14695981039346656037UL;
        foreach (var row in rows)
        {
            foreach (var c in row) value=unchecked((value^c)*1099511628211UL);
            value=unchecked(value*1099511628211UL);
        }
        return value.ToString("x16");
    }
}
