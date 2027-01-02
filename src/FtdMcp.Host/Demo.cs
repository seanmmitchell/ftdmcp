using FtdMcp.Core;

namespace FtdMcp.Host;

public sealed class DemoGrid
{
    public Dictionary<(int X,int Y,int Z), string> Blocks { get; } = new();
    public Dictionary<string,int> Added { get; } = new();
    public Stack<(string Author, string Edit, (int X,int Y,int Z)[] Cells)> History { get; } = new();
    public DemoGrid Copy()
    {
        var grid = new DemoGrid();
        foreach (var entry in Blocks) grid.Blocks.Add(entry.Key, entry.Value);
        foreach (var entry in Added) grid.Added.Add(entry.Key, entry.Value);
        return grid;
    }
}

public sealed class DemoBoard
{
    public Dictionary<string, ShipDraft> Fleet { get; } = new();
    public Dictionary<string, ShipDraft> Files { get; } = new();
    public Dictionary<string, DemoGrid> Grids { get; } = new() { [""] = new DemoGrid() };
    public DemoGrid Grid => Grids[""];
}

public sealed partial class DemoDesigner(DemoBoard board, string player) : IDesigner, ILiveDesigner
{
    private sealed record Snapshot(int BaseCount, DemoGrid Grid);
    private string selected = "";
    private int y, z;
    private DemoGrid Grid => board.Grids[selected];
    public int X { get; set; }
    public bool Active { get; set; } = true;
    public bool DesignerAvailable => Active;
    public string? Target => Active ? $"demo/{player}/{X}/{y}/{z}/{selected}" : null;
    public string Marker => $"Demo at ({X},{y},{z}), {Grid.Blocks.Count} occupied cells";
    private IEnumerable<(int X,int Y,int Z)> Cells(Deck d) => d.Cells().Select(c => (X + c.X, y, z + c.Z));
    public string? Check(Deck deck) => Cells(deck).Any(Grid.Blocks.ContainsKey)
        ? "Another block occupies the preview area." : null;
    public void Show(Deck? deck) { }
    public void ShowShip(ShipDraft? draft) { }
    public IEnumerable<string> UsedNames() => board.Fleet.Values.Concat(board.Files.Values).Select(s => s.Design.Name);

    private static int BaseCount(ShipDraft m) => (m.Snapshot as Snapshot)?.BaseCount ?? m.Blocks.Count;
    private ShipReading Read(ShipDraft m) => new() { ShipId = m.Id, Name = m.Design.Name,
        Blocks = BaseCount(m) + board.Grids[m.Id].Added.Values.Sum(), Selected = m.Id == selected };
    public Reply Spawn(ShipDraft draft)
    {
        foreach (var member in draft.Members)
        {
            board.Fleet.Add(member.Id,member);
            board.Grids.Add(member.Id, (member.Snapshot as Snapshot)?.Grid ?? new DemoGrid());
        }
        var response = Reply.Success($"Demo generated {draft}.");
        response.Ships = draft.Members.Select(Read).ToArray();
        return response;
    }
    public ShipDraft Import(ShipOrder order)
    {
        var library = order.FileId == null ? board.Fleet : board.Files;
        if (!library.TryGetValue(order.FileId ?? order.ShipId ?? "",out var existing))
            throw new ArgumentException("Unknown demo ship or blueprint.");
        var shape = new FleetDesign { Name = order.Name ?? existing.Design.Name, Length = existing.Design.Length,
            Beam = existing.Design.Beam, Depth = existing.Design.Depth };
        var grid = order.FileId == null ? board.Grids[existing.Id].Copy() : new DemoGrid();
        return new ShipDraft(shape,new Snapshot(BaseCount(existing),grid),BaseCount(existing)+grid.Added.Values.Sum());
    }
    public Reply Fleet(Request request)
    {
        if (request.Action == "blueprints")
            return ShipReading.Page(board.Files.Select(f => new ShipReading { FileId = f.Key, Name = f.Value.Design.Name,
                Blocks = BaseCount(f.Value) }),request.Offset,request.Name);
        if (request.Action == "ships")
        {
            var page = ShipReading.Page(board.Fleet.Values.Select(Read),request.Offset,request.Name);
            if (board.Fleet.TryGetValue(selected,out var mine))
                page.CurrentShip = new CurrentShip { ShipId = mine.Id, Name = mine.Design.Name, Reason = "In build mode" };
            return page;
        }
        if (request.ShipId == null || !board.Fleet.TryGetValue(request.ShipId, out var ship)) return Reply.Fail("Unknown demo ship.");
        if (request.Action == "edit_ship")
        {
            selected = request.ShipId;
            (X,y,z) = request.Cell is { Length: 3 } c ? (c[0],c[1],c[2]) : (0,0,0);
        }
        return ShipReading.Page(new[] { Read(ship) },0);
    }
    public Reply Place(Deck deck)
    {
        var conflict = Check(deck);
        if (conflict != null) return Reply.Fail(conflict);
        var cells = Cells(deck).ToArray();
        foreach (var pos in cells) Grid.Blocks.Add(pos, deck.Id);
        Grid.Added[deck.Id] = deck.Blocks().Count();
        Grid.History.Push((player, deck.Id, cells));
        return Reply.Success($"Demo placed {deck.Blocks().Count()} blocks covering {cells.Length} cells.");
    }
    public Reply Undo()
    {
        if (!Grid.History.TryPeek(out var last) || last.Author != player)
            return Reply.Fail("No eligible edit by this player at the top of the history.");
        if (!last.Cells.All(cell => Grid.Blocks.GetValueOrDefault(cell) == last.Edit))
            return Reply.Fail("The edit has changed.");
        Grid.History.Pop();
        Grid.Added.Remove(last.Edit);
        foreach (var pos in last.Cells) Grid.Blocks.Remove(pos);
        return Reply.Success("Demo edit undone.");
    }
}

public sealed class DemoClient : IBuilder
{
    private readonly DemoDesigner game = new(new DemoBoard(), "local");
    private readonly EditSession session;
    public DemoClient() { session=new EditSession(game); }
    public Reply Send(Request request)
    {
        lock (session)
        {
            if (request.Action != "startup") game.Live.Tick(20);
            return session.Execute(request);
        }
    }
}
