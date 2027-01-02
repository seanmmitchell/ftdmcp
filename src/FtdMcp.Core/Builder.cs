namespace FtdMcp.Core;

public sealed partial class Request
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Action { get; set; } = "";
    public string DesignId { get; set; } = "";
    public ShipOrder[]? Orders { get; set; }
    public bool Override { get; set; }
    public ShipRequirements? Requirements { get; set; }
    public string? ShipId { get; set; }
    public string? Name { get; set; }
    public int Member { get; set; }
    public int Offset { get; set; }
    public bool IncludeShips { get; set; }
    public int[]? Cell { get; set; }
    public string Adjustment { get; set; } = "";
    public int Beam { get; set; }
    public string? Target { get; set; }
    public string? PreviewId { get; set; }
    public int Length { get; set; }
    public int Width { get; set; } = 1;
    public string Material { get; set; } = "metal";
    public long Expires { get; set; }
}

public sealed partial class Reply
{
    public bool Consumed { get; set; }
    public bool LimitsOverridden { get; set; }
    public long? PreviewBlocks { get; set; }
    public ShipReading[]? Ships { get; set; }
    public ShipRequirements?[]? MemberRequirements { get; set; }
    public int? NextOffset { get; set; }
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? Target { get; set; }
    public string? PreviewId { get; set; }
    public string? Preview { get; set; }
    public string? Marker { get; set; }
    public static Reply Fail(string message) => new() { Message = message };
    public static Reply Success(string message) => new() { Ok = true, Message = message };
}

public sealed class Deck
{
    public static readonly IReadOnlyDictionary<string, Guid> Materials = new Dictionary<string, Guid>
    {
        ["metal"] = new Guid("ab699540-efc8-4592-bc97-204f6a874b3a"),
        ["wood"] = new Guid("9a0ae372-beb4-4009-b14e-36ed0715af73"),
        ["alloy"] = new Guid("3cc75979-18ac-46c4-9a5b-25b327d99410")
    };

    // Each row is packed from its near edge into vanilla beams, then one shorter tail.
    private static readonly Dictionary<string, Guid[]> Beams = new()
    {
        ["metal"] = [new("2a22f176-01c2-42f2-a7d2-2c7054504aa9"), new("46f54639-5f91-4731-93eb-e5c0a7460538"), new("a7f5d8de-4882-4111-9d01-436493e5b2d8")],
        ["wood"] = [new("de36c624-8c78-4b52-8d86-431cec16a306"), new("39553630-8281-40e4-96fb-b01c1f3537e6"), new("05475442-0e52-4e0b-9fbb-2715f0e54f97")],
        ["alloy"] = [new("8f9dbf41-6c2d-4e7b-855d-b2432c6942a2"), new("649f2aec-6f59-4157-ac01-0122ce2e6dad"), new("9411e401-27da-4546-b805-3334f200f055")]
    };

    public IEnumerable<(int X, int Z, int Length, Guid Item)> Blocks()
    {
        for (int x = -Width / 2; x <= Width / 2; x++)
            for (int z = 0; z < Length; z += 4)
            {
                int size = Math.Min(4, Length - z);
                yield return (x, z, size, size == 1 ? Materials[Material] : Beams[Material][size - 2]);
            }
    }

    public int Length { get; }
    public int Width { get; }
    public string Material { get; }
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public Deck(int length, int width, string material)
    {
        if (length is < 1 or > 16 || width is < 1 or > 9 || width % 2 == 0)
            throw new ArgumentException("Use a length from 1 to 16 and an odd width from 1 to 9.");
        if (material == null || !Materials.ContainsKey(material))
            throw new ArgumentException("Choose metal, wood or alloy.");
        Length = length;
        Width = width;
        Material = material;
    }

    // The marker is the middle of the near edge. Forward is local +Z.
    public IEnumerable<(int X, int Z)> Cells()
    {
        for (int z = 0; z < Length; z++)
            for (int x = -Width / 2; x <= Width / 2; x++)
                yield return (x, z);
    }
    public override string ToString() => $"{Length} m forward, {Width} m wide, {Material}, {Length * Width} cells";
}

public interface IDesigner
{
    bool DesignerAvailable { get; }
    Reply Fleet(Request request);
    ShipDraft Import(ShipOrder order);
    // Live ships and saved designs. New ships avoid these names.
    IEnumerable<string> UsedNames();
    // Changes when the active construct, local player, marker or orientation changes.
    string? Target { get; }
    string Marker { get; }
    string? Check(Deck deck);
    void Show(Deck? deck);
    void ShowShip(ShipDraft? draft);
    Reply Spawn(ShipDraft draft);
    Reply Place(Deck deck);
    Reply Undo();
}

public sealed class EditSession(IDesigner game)
{
    private readonly Lazy<BuildInfo> build = new(() => BuildInfo.Read(game.GetType().Assembly));
    private Deck? pending;
    private string? target;
    private readonly Dictionary<string, Reply> results = new();
    private readonly Queue<string> history = new();
    public Deck? Pending => pending;
    public ShipDraft? Ship { get; private set; }
    public string? PreviewId => Ship?.Id ?? pending?.Id;
    private string? Description => Ship?.ToString() ?? pending?.ToString();

    public void Refresh()
    {
        if ((PreviewId != null && target != game.Target) || (pending != null && game.Check(pending) != null))
            Clear();
    }

    public void Clear()
    {
        pending = null;
        Ship = null;
        target = null;
        game.ShowShip(null);
        game.Show(null);
    }

    // All access, including bridge requests, runs on the game thread.
    public Reply Execute(Request request)
    {
        var result = ExecuteCore(request);
        result.ModVersion=LiveOptions.Version;
        result.ModBuild=LiveOptions.BuildId;
        if (request.Action is "startup" or "inspect" or "edit_status")
        {
            // Include the actual protocol even on early rejection of a different one.
            result.Protocol = LiveEdits.Protocol;
            result.ModInfo = build.Value.Copy();
            result.DesignerAvailable = game.DesignerAvailable;
        }
        return result;
    }

    private Reply ExecuteCore(Request request)
    {
        if (!Guid.TryParseExact(request.Id, "N", out _))
            return Reply.Fail("Invalid request ID.");
        // Before target checks, preview refresh, edit routing and history. Even an
        // incompatible companion needs the actual protocol and build to diagnose it.
        if (request.Action == "startup") return new Reply { Ok = true };
        if (LiveEdits.IsLive(request.Action))
        {
            if (request.Expires!=0 && request.Expires<DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                return Reply.Fail("Live request expired. Verify the operation ID before retrying.");
            if (game is not ILiveDesigner live) return Reply.Fail("Live editing is unavailable.");
            request.Requester=null;
            if (request.Protocol!=LiveEdits.Protocol) return Reply.Fail("Use matching 0.8 MCP and mod versions. Expected protocol "+LiveEdits.Protocol+".");
            var routed=live.Route(request) ?? live.Live.Execute(request);
            routed.Protocol=LiveEdits.Protocol;
            return routed;
        }
        if (results.TryGetValue(request.Id, out var previous)) return previous;
        Refresh();
        Reply reply;
        try { reply = Dispatch(request); }
        catch (ArgumentException e) { reply = Reply.Fail(e.Message); }
        if (game is ILiveDesigner designer && request.Action is "inspect" or "read_ship")
        {
            designer.Live.Describe(reply,request.ShipId);
            designer.Describe(reply);
        }
        reply.Protocol=LiveEdits.Protocol;
        reply.Target = game.Target;
        reply.Marker = game.Marker;
        reply.PreviewId = PreviewId;
        reply.Preview = Description;
        reply.LimitsOverridden = Ship?.OverrideLimits ?? false;
        reply.PreviewBlocks = Ship?.TotalBlocks;
        if (Ship != null && Ship.Members.Any(m => m.Requirements != null))
            reply.MemberRequirements = Ship.Members.Select(m => m.Requirements).ToArray();
        results.Add(request.Id, reply);
        history.Enqueue(request.Id);
        if (history.Count > 128) results.Remove(history.Dequeue());
        return reply;
    }

    // Revising the dimensions of a pending preset keeps its name.
    private string PendingName(string designId) => Ship is { Members.Count: 1, Snapshot: null } && Ship.Design.Id == designId
        ? Ship.Design.Name : ShipNames.Suggest(Catalog.Find(designId),game.UsedNames());

    private Reply Dispatch(Request request)
    {
        if (request.Expires != 0 && request.Expires < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            return Reply.Fail("Command expired. Inspect the marker again.");
        if (game.Target == null) return Reply.Fail("Enter Designer to build a ship.");
        if (request.Action == "inspect")
        {
            var state = Reply.Success(PreviewId == null ? "Ready. No pending preview." : $"Preview: {Description}.");
            if (request.IncludeShips)
            {
                var fleet = game.Fleet(new Request { Action="ships" });
                state.Ships = fleet.Ships;
                state.NextOffset = fleet.NextOffset;
                state.CurrentShip = fleet.CurrentShip;
                if (!fleet.Ok) state.Message += " " + fleet.Message;
            }
            return state;
        }
        if (request.Action is "ships" or "read_ship" or "blueprints")
            return game.Fleet(request);
        if (request.Target != game.Target)
            return Reply.Fail("Ship or marker changed. Inspect again.");
        if (request.PreviewId != PreviewId)
            return Reply.Fail("The preview changed. Inspect again.");
        if (Ship != null && Ship.Members.Any(m => m.Requirements != null) &&
            request.Action is "ship" or "fleet" or "preview")
        {
            if (request.Action != "ship" || Ship.Members.Count != 1 || request.DesignId != Ship.Design.Id ||
                (request.Requirements != null && !Ship.Requirements!.SameAs(request.Requirements)))
                return Reply.Fail("Cancel the constrained preview before changing the brief or switching projects.");
            request.Requirements = Ship.Requirements;
        }
        switch (request.Action)
        {
            case "focus":
            case "edit_ship":
                if (PreviewId != null) return Reply.Fail("Finish or cancel the preview before switching ships.");
                if (request.Cell != null && (request.Cell.Length != 3 || request.Cell.Any(n => n is < -4096 or > 4096)))
                    return Reply.Fail("Use a local [x,y,z] cell in range.");
                return game.Fleet(request);
            case "fleet":
            case "ship":
            case "adjust":
                var draft = request.Action switch
                {
                    "fleet" => ShipDraft.Group(request.Orders, game.Import, request.Override, game.UsedNames),
                    "ship" => new ShipDraft(request.DesignId, request.Length, request.Beam, request.Name ?? PendingName(request.DesignId), request.Requirements).WithBudget(request.Override),
                    _ => Ship?.Adjust(request.Adjustment,request.Member) ?? throw new ArgumentException("Preview a new ship first.")
                };
                game.ShowShip(draft);
                game.Show(null);
                Ship = draft;
                pending = null;
                target = request.Target;
                return Reply.Success($"Preview: {draft}. Say build it or cancel.");
            case "preview":
            case "resize":
                if (request.Action == "preview" && request.ShipId != null)
                {
                    if (PreviewId != null || request.Cell == null)
                        return Reply.Fail("Cancel any previous preview, then specify the ship and cell together.");
                    _ = new Deck(request.Length, request.Width, request.Material);
                    var moved = Dispatch(new Request { Action="edit_ship", ShipId=request.ShipId, Cell=request.Cell, Target=game.Target });
                    if (!moved.Ok || game.Target == null) return Reply.Fail(moved.Message);
                    request.Target = game.Target;
                }
                else if (request.Cell != null) return Reply.Fail("A cell requires a live ship ID.");
                if (request.Action == "resize" && pending == null)
                    return Reply.Fail("There is no preview to resize.");
                var deck = request.Action == "resize"
                    ? new Deck(request.Length, pending!.Width, pending.Material)
                    : new Deck(request.Length, request.Width, request.Material);
                var reason = game.Check(deck);
                if (reason != null) return Reply.Fail(reason);
                game.ShowShip(null);
                Ship = null;
                game.Show(deck);
                pending = deck;
                target = request.Target;
                return Reply.Success($"Preview: {deck}.");
            case "cancel":
                Clear();
                return Reply.Success("Preview cancelled.");
            case "apply":
                if (Ship != null)
                {
                    var selected = Ship;
                    var result = game.Spawn(selected);
                    if (result.Ok || result.Consumed) Clear();
                    return result;
                }
                if (pending == null) return Reply.Fail("Create a preview first.");
                var chosen = pending;
                Clear();
                return game.Place(chosen);
            case "undo":
                if (PreviewId != null) return Reply.Fail("Cancel the preview before undoing.");
                return game.Undo();
            default:
                return Reply.Fail("Unknown builder action.");
        }
    }
}
