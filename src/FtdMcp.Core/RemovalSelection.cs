namespace FtdMcp.Core;

public sealed partial class Request
{
    public RemovalSelection? Remove { get; set; }
    public ReplacementSelection? Replace { get; set; }
}

public sealed class ReplacementSelection : RemovalSelection
{
    public string WithBlock { get; set; }="";
}

// A selector only exists during preview. Approval always refers to frozen individual steps.
public class RemovalSelection
{
    public string? SelectionId { get; set; }
    public string? Grid { get; set; }
    public int[][]? Cells { get; set; }
    public int[]? Min { get; set; }
    public int[]? Max { get; set; }
    public string? Block { get; set; }
    public bool AllBlocks { get; set; }

    public void Validate()
    {
        if (Grid?.Length>80 || Block!=null && (string.IsNullOrWhiteSpace(Block) || Block.Length>180))
            throw new ArgumentException("Choose one grid and an exact block name or GUID.");
        if (SelectionId!=null)
        {
            if (string.IsNullOrWhiteSpace(SelectionId) || SelectionId.Length>80 || Cells!=null ||
                Min!=null || Max!=null || Block!=null || AllBlocks)
                throw new ArgumentException("Use selectionId alone instead of a block filter, cells or box.");
        }
        else if (Cells!=null)
        {
            if (Cells.Length is <1 or >8192 || Min!=null || Max!=null || AllBlocks)
                throw new ArgumentException("Use 1–8192 cells or one inclusive box, never both.");
            foreach (var cell in Cells) VesselPlans.Cell(cell);
        }
        else
        {
            if (Min==null || Max==null || AllBlocks==(Block!=null))
                throw new ArgumentException("For a box provide min, max and either an exact block filter or allBlocks=true.");
            VesselPlans.Volume(Min,Max);
        }
    }

    public IEnumerable<(int x,int y,int z)> Positions()
    {
        Validate();
        if (SelectionId!=null) throw new ArgumentException("Resolve the frozen selection before enumerating cells.");
        if (Cells!=null)
        {
            foreach (var c in Cells) yield return (c[0],c[1],c[2]);
            yield break;
        }
        for (int z=Min![2];z<=Max![2];z++)
        for (int y=Min[1];y<=Max[1];y++)
        for (int x=Min[0];x<=Max[0];x++) yield return (x,y,z);
    }
}

public interface IRemovalPlanner
{
    EditOp[] SelectRemovals(string ship,RemovalSelection selection);
}
