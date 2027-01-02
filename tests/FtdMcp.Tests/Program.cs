using FtdMcp.Core;
using FtdMcp.Host;
using FtdMcp.Mod;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

if (args is ["--startup-fixture", var transport])
{
    await McpHost.RunAsync(new StartupChecks.Fixture(), transport == "http");
    return;
}

if (args is ["--designer-proof"] or ["--demo-proof"])
{
    await DesignerProof.Run(args[0]=="--demo-proof");
    return;
}

int passed = 0;
string[] stdioTools=[];
const string guideUri = "ftdmcp://guides/ftd-builder";
string builderGuide = "";
void Check(string test, Action body)
{
    body();
    Console.WriteLine($"PASS  {test}");
    passed++;
}
static void Require(bool condition, string message = "Condition failed")
{
    if (!condition) throw new InvalidOperationException(message);
}
static void Reject(Action action)
{
    try { action(); }
    catch (ArgumentException) { return; }
    throw new Exception("Invalid input accepted.");
}
static Request At(EditSession s, string text)
{
    var state = s.Execute(new Request { Action = "inspect" });
    var r = Commands.Parse(text);
    r.Target = state.Target;
    r.PreviewId = state.PreviewId;
    return r;
}
static Reply Run(EditSession s, string text) => s.Execute(At(s, text));
static EditSession NewSession() => new(new DemoDesigner(new DemoBoard(), "player"));
Check("receipts survive restart, duplicate submission and interrupted writes", ReceiptChecks.Verify);
Check("real and resized gun pads, system recipes and matched stability trials",VesselChecks.Verify);
Check("survey, recipe, clearance, telemetry and save policies",LiveChecks.Combat);
Check("vehicle profiles and propulsion budgets",VehicleChecks.Run);
Check("signed drive mixing, adaptive policy limits and budgeting",VehicleTuningChecks.Run);
Check("engineering contracts, damage attribution, passages and monitoring",EngineeringChecks.Run);
Check("compact MCP results, lossless data and warning retention during polling",EngineeringChecks.Responses);
Check("reviewed inputs stay detached and forecasts follow the approved operations",LiveChecks.ReviewedInputs);
Check("64-block removal, one preview and apply, compact progress, changed target and retries",LiveChecks.RemovalBatch);
Check("assembly moves, stamps and safety",AssemblyChecks.Run);
Check("orthographic rendering, fairing and orientation",GeometryChecks.Verify);
Check("native batch conflicts, safe undo, actor scope and stale previews", LiveChecks.Collaboration);
Check("Receipt coalescing, proposal history and MCP diagnostics", ClientReliabilityChecks.Verify);
Check("Idle cleanup waits for both the quiet period and the previous collection cooldown",()=>
{
    Require(IdleMemory.CheckAt(1000,0)==31000);
    Require(IdleMemory.CheckAt(40000,331000)==331000);
    Require(IdleMemory.CheckAt(330000,331000)==360000);
});
Check("Idle previews release capacity while reviewed and submitted plans survive",PlanChecks.IdlePreviews);
Check("Startup preserves previews and redacts bridge details", StartupChecks.Contract);
Check("Large replies keep every object whole, resume exactly and end with the omission", ResponseLimitChecks.Pages);
Check("Oversized plans are omitted whole and previewed in full by saved ID", ResponseLimitChecks.Plans);
Check("Trimming never hides uncertain work or changes the outcome", ResponseLimitChecks.Safety);
Check("Saved lists expire, stay on one ship and evict the oldest", ResponseLimitChecks.Lifetime);
Check("Rejected single and multipart previews preserve undo history",PlanChecks.RejectedPreviewHistory);
Check("Bounded independent placement and configuration dispatch",PlanChecks.IndependentDispatch);
Check("Occupancy masks and geometric contact against exhaustive search",SelectionChecks.VolumeSearch);
Check("360-step staged preview, grouped verification, cancellation and selective undo",PlanChecks.Multi);
Check("Refused swap groups halve on later frames without losing or repeating steps",PlanChecks.GroupRetry);
Check("Interrupted uploads can be found, resumed and protected from stale cancellation",PlanChecks.UploadRecovery);
Check("Cancellation and revocation immediately distinguish unsent work from in-flight changes",PlanChecks.CancellationReadback);
Check("Material retries preserve priority without rescanning unfunded steps after every dispatch",PlanChecks.MaterialRescan);
Check("A fresh readback can disagree with a recorded success without changing history",LiveChecks.ChangedReadback);
Check("Default compact receipts, active readback, stable exception paging and replay protection",LiveChecks.DetailViews);
Check("A result where every step failed keeps its totals and every row",LiveChecks.AllFailed);
Check("Guest summaries retain full totals and mixed unknown outcomes warn against replay",ClientReliabilityChecks.GuestResults);
Check("Recovery evidence after reconnect, cursors and effective settings",PlanChecks.Repair);
Check("Bulk replacement selector freezes source identity, rotation and matching roots",PlanChecks.Selections);
Check("Multi-plan undo retains dependencies and reverses only selected tuning",PlanChecks.CombinedUndo);
Check("Dependent edits pin existing targets and allow configuration after placement",PlanChecks.DependencyIdentity);
Check("Reviewed edits retain their reversal guarantees through dispatch",PlanChecks.ReviewedReversal);
Check("A live undo conflict preserves its support chain and allows independent reversals",PlanChecks.UndoConflict);
Check("Adaptive rules require approved, verified work and respect revocation",PlanChecks.AdaptiveApproval);
Check("Mixed edits and their undo require complete approval before claiming work",PlanChecks.MixedApproval);
Check("Large undo previews page across the full selection without reserving work",PlanChecks.UndoPages);
Check("Full and selective undo stay available near the plan memory limit",PlanChecks.UndoAtCapacity);
Check("Preview timeouts retain local and guest operation IDs",EngineeringChecks.PreviewTimeouts);
Check("Review polling keeps approvals, pending work and engineering advice scoped to one live copy",PlanChecks.ShipScope);
Check("Slow material checks yield and resume without starving eligible steps",PlanChecks.MaterialBudget);
Check("one new dispatch per frame after prior native verification", LiveChecks.DispatchCadence);
Check("spending priority, queue resumption, cancellation, dependencies and retries", LiveChecks.Recovery);
Check("F8 approval follows the exact reviewed operation across clients", LiveChecks.Voice);
Check("in-game banner summarizes the offer without an approval prompt",LiveChecks.Banner);
Check("guest proposals need a separate, single-use host decision",LiveChecks.Proposal);

Check("stock and resized hulls have connected shells, sealed interiors and free mounts",
    () => FleetChecks.Verify(Catalog.Designs.ToArray()));
Check("stock, enlarged and narrow builds have clear walking routes, engine bays and supported propulsion",
    () => OutfitChecks.Verify(Catalog.Designs.ToArray()));
Check("installer refuses an open game and backs up a previous mod on an isolated player folder", () =>
{
    var scratch = Directory.CreateTempSubdirectory("ftdmcp-install-");
    var package = Path.Combine(scratch.FullName,"release");
    var player = scratch.CreateSubdirectory("player").FullName;
    var mod = Path.Combine(player, "Mods", "FtdMcp");
    try
    {
        int builds=0;
        void Prepare()
        {
            builds++;
            Directory.CreateDirectory(package);
            File.WriteAllText(Path.Combine(package, "FtdMcp.Mod.dll"),"first");
            File.WriteAllText(Path.Combine(package, "plugin.json"),"""{"name":"FtdMcp"}""");
            File.WriteAllText(Path.Combine(package, "header.header"),"""{"ComponentId":{"Guid":"482d184b-b0e1-4d16-aeca-153918bbbddd"}}""");
        }
        try { ModInstall.Install(package, player, () => true, Prepare); throw new Exception("Updated a running game"); }
        catch (IOException e) when (e.Message.Contains("is open")) { }
        Require(!Directory.Exists(mod) && builds==0);
        Check("portable installation compiles once and rechecks game state before installing", () =>
        {
            try { ModInstall.Install(package, player, () => builds>0, Prepare); throw new Exception("Game opened mid-build"); }
            catch (IOException e) when (e.Message.Contains("is open")) { }
            Require(!Directory.Exists(mod) && builds==1);
            ModInstall.Install(package, player, () => false, Prepare);
            Require(builds==1 && File.ReadAllText(Path.Combine(mod,"FtdMcp.Mod.dll"))=="first");
        });
        File.WriteAllText(Path.Combine(package, "FtdMcp.Mod.dll"),"second");
        ModInstall.Install(package, player, () => false);
        Require(File.ReadAllText(Path.Combine(mod, "FtdMcp.Mod.dll")) == "second");
        var backup = Directory.GetDirectories(Path.Combine(player, "FtdMcpBackups")).Single();
        Require(File.ReadAllText(Path.Combine(backup, "FtdMcp.Mod.dll")) == "first");
        File.Delete(Path.Combine(package,"plugin.json"));
        try { ModInstall.Install(package,player,()=>false,Prepare); throw new Exception("Rebuilt an incomplete package"); }
        catch (IOException e) when (e.Message.Contains("Incomplete mod")) { }
        Require(builds==1 && File.ReadAllText(Path.Combine(mod,"FtdMcp.Mod.dll"))=="second");
    }
    finally
    {
        foreach (var f in scratch.GetFiles("*",SearchOption.AllDirectories)) f.Delete();
        foreach (var dir in scratch.GetDirectories("*",SearchOption.AllDirectories).OrderByDescending(d => d.FullName.Length)) dir.Delete();
        scratch.Delete();
    }
});
Check("every ship and catalogue query owns its profile, mounting pads and dimensions", () =>
{
    var originals = JsonSerializer.Serialize(Catalog.Designs);
    foreach (var item in Catalog.Designs)
    {
        var draft = new ShipDraft(item.Id);
        var clean = new ShipDraft(item.Id);
        item.Name = "Personal project";
        item.Widths[0] = 0;
        item.Mounts[0].Z = -1;
        draft.Design.Length++;
        draft.Design.Widths[1] = 0;
        draft.Design.Mounts[0].Diameter = 99;
        Require(JsonSerializer.Serialize(clean.Design) == JsonSerializer.Serialize(Catalog.Find(item.Id)));
        Require(clean.Blocks.SequenceEqual(Outfit.Build(clean.Design)));
        Require(clean.Blocks.SequenceEqual(new ShipDraft(item.Id).Blocks));
        Require(FtdMcp.Host.ShipChecks.MassCenterDepth(clean.Blocks) > 0);
    }
    Require(JsonSerializer.Serialize(Catalog.Designs) == originals);
});
Check("preset labels agree across the catalog, gallery and guide, and new ships get their own names", () =>
{
    var fleet = Catalog.Designs;
    Require(fleet.Select(d => d.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == fleet.Count);
    string folder = Path.Combine(AppContext.BaseDirectory,"fleet");
    string guide = File.ReadAllText(Path.Combine(folder,"DESIGNS.md"));
    string html = File.ReadAllText(Path.Combine(folder,"gallery.html"));
    const string tag = "<script id=\"catalog\" type=\"application/json\">";
    int start = html.IndexOf(tag,StringComparison.Ordinal);
    Require(start >= 0);
    start += tag.Length;
    using var gallery = JsonDocument.Parse(html[start..html.IndexOf("</script>",start,StringComparison.Ordinal)]);
    var names = gallery.RootElement.EnumerateArray().ToDictionary(
        entry => entry.GetProperty("id").GetString()!,entry => entry.GetProperty("name").GetString());
    Require(names.Count == fleet.Count);
    static string Title(string word) => char.ToUpperInvariant(word[0]) + word[1..];
    foreach (var d in fleet)
    {
        Require(System.Text.RegularExpressions.Regex.IsMatch(d.Name, "^[A-Z][a-z]+$"),d.Id);
        Require(names[d.Id] == d.Name && guide.Contains($"| {Title(d.Class)} | {Title(d.Style)} | {d.Name} |"),d.Name);
        var s = NewSession();
        Require(Run(s,$"build a new {d.Style} {d.Class}").Ok && !ShipNames.IsPreset(s.Ship!.Design.Name));
        Require(Run(s,$"build two {d.Style} {d.Class}s").Ok);
        Require(Run(s,"make ship two longer").Ok);
        var copies = Run(s,"build it").Ships!;
        Require(copies.Length == 2 && copies.All(c => !ShipNames.IsPreset(c.Name)) && copies[0].Name != copies[1].Name &&
            copies[0].ShipId != copies[1].ShipId,d.Id);
        var clone = s.Execute(new Request { Action = "fleet", Target = Run(s,"inspect").Target,
            Orders = [new ShipOrder { ShipId = copies[1].ShipId }] });
        Require(clone.Ok && Run(s,"build it").Ships!.Single().Name == copies[1].Name,d.Id);
        // Every suggestion has to be valid to preview and to save.
        var taken = new List<string>();
        for (int i = 0; i < 40; i++) taken.Add(ShipNames.Suggest(d,taken));
        Require(taken.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 40 && taken.All(n => !ShipNames.IsPreset(n) &&
            ShipOrder.ValidateName(n) == n && CombatRules.BlueprintName(n) == n),d.Id);
    }
    // The player can still choose the preset's own name. A revised preview keeps whichever name it had.
    var named = NewSession();
    Request Ask(string? name,int length = 0) => new() { Action = "ship", DesignId = "sleek-cruiser", Name = name, Length = length,
        Target = Run(named,"inspect").Target, PreviewId = named.PreviewId };
    Require(named.Execute(Ask("Mistral")).Ok && named.Ship!.Design.Name == "Mistral");
    Require(named.Execute(Ask(null,119)).Ok && named.Ship!.Design.Name == "Mistral" && named.Ship.Design.Length == 119);
    Require(Run(named,"make it longer").Ok && named.Ship!.Design.Name == "Mistral" && Run(named,"cancel").Ok);
    var mixed = ShipDraft.Group([new ShipOrder { DesignId="fast-frigate" },new ShipOrder { DesignId="fast-frigate",Name="Kestrel" }],_ => throw new Exception());
    Require(mixed.Members[0].Design.Name != "Kestrel" && mixed.Members[1].Design.Name == "Kestrel");
    var birds = new List<string>();
    for (int i = 0; i < 16; i++) birds.Add(ShipNames.Suggest(Catalog.Find("fast-frigate"),birds));
    Require(ShipDraft.Group([new ShipOrder { DesignId="fast-frigate" }],_ => throw new Exception(),used:() => birds.Skip(1)).Design.Name == birds[0]);
    // Ships built one at a time, or saved earlier, don't share a name either.
    var port = new DemoBoard();
    port.Files.Add("old",new ShipDraft("fast-corvette",name:"Kestrel"));
    var yard = new EditSession(new DemoDesigner(port,"solo"));
    var built = Enumerable.Range(0,20).Select(_ => { Require(Run(yard,"build a new fast corvette").Ok); return Run(yard,"build it").Ships!.Single().Name; })
        .Append("Kestrel").ToArray();
    Require(built.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 21,string.Join(",",built));
});
Check("ship phrases, revisions, stale confirmation, cancellation and one-time spawn", () =>
{
    var s = NewSession();
    foreach (var d in Catalog.Designs)
    {
        var result = Run(s, $"build a new {d.Style} {d.Class}");
        Require(result.Ok && s.Ship?.Design.Id == d.Id, result.Message);
        var stale = At(s, "build it");
        foreach (var change in new[] { "longer", "shorter", "wider", "narrower" })
        {
            var next = Run(s, $"make it {change}");
            Require(next.Ok && next.PreviewId != result.PreviewId, next.Message);
            result = next;
        }
        Require(s.Ship!.Design.Length == d.Length && s.Ship.Design.Beam == d.Beam);
        Require(!s.Execute(stale).Ok);
        Require(Run(s,"cancel").Ok && !Run(s, "build it").Ok);
    }
    Require(Run(s, "build a new sleek cruiser").Ok);
    var submit = At(s, "build it");
    var first = s.Execute(submit);
    Require(first.Ok && first.Message.Contains("sleek cruiser") && s.Ship == null);
    Require(ReferenceEquals(first, s.Execute(submit)) && !Run(s, "build it").Ok);
});
Check("all deck shapes pack every cell exactly once", () =>
{
    foreach (var material in Deck.Materials.Keys)
    for (int length = 1; length <= 16; length++)
    for (int width = 1; width <= 9; width += 2)
    {
        var deck = new Deck(length, width, material);
        var cells = deck.Blocks().SelectMany(b => Enumerable.Range(0,b.Length).Select(i => (b.X, b.Z + i))).ToArray();
        Require(cells.Length == width * length);
        Require(cells.ToHashSet().SetEquals(deck.Cells()));
        Require(deck.Blocks().Count() == width * ((length + 3) / 4));
    }
});
Check("speech forms, resize, apply once, undo", () =>
{
    var board = new DemoBoard();
    var session = new EditSession(new DemoDesigner(board,"guest"));
    Require(Run(session, "make the bow longer").Ok && session.Pending is { Length: 4, Width: 1, Material: "metal" });
    Require(Run(session, "cancel").Ok);
    Require(Run(session, "Extend this deck four metres forward in metal.").Ok);
    Require(session.Pending!.Blocks().Single().Length == 4);
    var stale = At(session, "build it");
    Require(Run(session, "make it two meters instead").Ok);
    Require(!session.Execute(stale).Ok);
    var submit = At(session, "build it");
    Require(session.Execute(submit).Ok && session.Execute(submit).Ok);
    Require(board.Grid.History.Count == 1 && board.Grid.Blocks.Count == 2);
    Require(Run(session,"undo that").Ok && board.Grid.Blocks.Count == 0);
});
Check("grammar rejects malformed and oversized requests", () =>
{
    foreach (var text in new [] { "deck -4", "row 0", "build it twice", "deck 4 by 2", "row 700", "deck 17", "deck 2 grass", "don't build it" })
        Reject(() => Commands.Parse(text));
    Reject(() => new Deck(0,1,"wood"));
    Reject(() => new Deck(5,3,"bad"));
    var s = NewSession();
    Require(!Run(s,"build it").Ok);
    Require(Run(s,"deck eight by three alloy").Ok);
    Require(Run(s,"make it five meters").Ok);
    Require(s.Pending is { Material: "alloy", Width: 3, Length: 5 });
    Require(Run(s,"cancel").Ok && !Run(s,"build it").Ok);
});
Check("movement, expired requests and leaving Designer invalidate edits", () =>
{
    var player = new DemoDesigner(new DemoBoard(), "guest");
    var s = new EditSession(player);
    var command = At(s, "deck 3");
    command.Expires = 1;
    Require(!s.Execute(command).Ok);
    Require(Run(s, "deck 3").Ok);
    var build = At(s, "apply");
    player.X = 1;
    Require(!s.Execute(build).Ok && s.Pending == null);
    Require(Run(s,"deck 8").Ok);
    player.Active = false;
    s.Refresh();
    Require(s.Pending == null && !Run(s, "inspect").Ok);
});
Check("guest overlap blocked, unrelated edit retained, undo respects author", () =>
{
    var board = new DemoBoard();
    var a = new EditSession(new DemoDesigner(board, "host"));
    var guest = new DemoDesigner(board, "guest") { X = 1 };
    var b = new EditSession(guest);
    Require(Run(a,"deck 4 by 3").Ok && Run(b,"deck 8").Ok);
    var old = At(a, "build it");
    Require(Run(b,"apply").Ok && !a.Execute(old).Ok);
    Require(!Run(a,"undo").Ok && board.Grid.Blocks.Count == 8);
    Require(Run(b,"undo").Ok);
    guest.X = 12;
    Require(Run(a,"deck 5").Ok && Run(b,"deck 4").Ok);
    Require(Run(a,"apply").Ok && Run(b,"apply").Ok);
    Require(!Run(a,"undo").Ok && Run(b,"undo").Ok && board.Grid.Blocks.Count == 5);
    board.Grid.Blocks[(0,0,2)] = "manual change";
    Require(!Run(a,"undo").Ok && board.Grid.Blocks.Count == 5);
});
Check("short trials distinguish list, roll and trim, ignore rapid calls and reset on edits", () =>
{
    var trial = new ShipTrial();
    var ship = new ShipReading { Engines = 2, MaxPower = 100, Materials = 20 };
    for (int i = 0; i < 12; i++)
    {
        trial.Observe(i,510,353,6);
        trial.Observe(i+.1,510,20,0);
    }
    Require(trial.Count == 12 && trial.Advice(ship).Contains("list") && trial.Advice(ship).Contains("trim"));
    trial.Observe(12,511,0,0);
    Require(trial.Count == 1 && !trial.Advice(ship).Contains("list"));
    for (int i = 13; i < 20; i++) trial.Observe(i,511,i%2 == 1 ? -10 : 9,0);
    Require(trial.Advice(ship).Contains("both directions") && !trial.Advice(ship).Contains("trim"));
    ship.Materials = 0;
    trial.Observe(30,511,0,0);
    Require(trial.Count == 1 && trial.Advice(ship).Contains("supply"));
});
Check("fleet spacing tolerates distant traffic, separates four rows and detects an occupied preview", () =>
{
    var occupied = new List<Berth> { new(200,100,30,10), new(0,140,75,10), new(0,100,50,8) };
    Require(Berth.Find(occupied.Take(1).ToArray(),100,100,18).Ahead == 100);
    for (int i = 0; i < 4; i++)
    {
        var berth = Berth.Find(occupied,100,100,18);
        Require(berth.Ahead > 140 && !occupied.Any(berth.Overlaps));
        Require(berth.Overlaps(new Berth(20,berth.Ahead+3,10,10)));
        occupied.Add(berth);
    }
    Reject(() => Berth.Find(new[] { new Berth(0,100,100,700) },100,100,18));
});
Check("spoken fleet requests and individual adjustments preserve sibling ships", () =>
{
    var session = NewSession();
    Require(Run(session,"build two sleek frigates").Ok);
    var first = session.Ship!.Members[0];
    Require(!Run(session,"make it longer").Ok && !Run(session,"make ship three longer").Ok);
    Require(Run(session,"make ship two longer").Ok);
    Require(ReferenceEquals(first,session.Ship.Members[0]) && first.Design.Length == 57);
    Require(session.Ship.Members[1].Design.Length == 67);
    Require(Run(session,"build it").Ships!.Length == 2);
});
Check("200,000 block budget counts nested snapshots and override stays local to a preview", () =>
{
    ShipDraft Fake(ShipOrder o) => new(new FleetDesign(),new object(),int.Parse(o.FileId!));
    ShipOrder[] sizes = [new() { FileId="110000" },new() { FileId="90000" }];
    Require(ShipDraft.Group(sizes,Fake).TotalBlocks==200000);
    sizes[1].FileId="90001";
    Reject(()=>ShipDraft.Group(sizes,Fake));
    Require(ShipDraft.Group(sizes,Fake,true).TotalBlocks==200001);
    Reject(()=>ShipDraft.Group(sizes,Fake));
    Reject(()=>ShipDraft.Group([],Fake,true));
});
Check("personal file lookup, paging, invalid sources and protected copies", () =>
{
    var board = new DemoBoard();
    var session = new EditSession(new DemoDesigner(board,"local"));
    for (int i = 0; i < 7; ++i)
        board.Files.Add("handle"+i,new ShipDraft("sleek-frigate",name:"Sirocco Rounded "+i));
    var page = session.Execute(new Request { Action="blueprints",Name="rounded" });
    Require(page.NextOffset == 6 && page.Ships?.Length == 6);
    var last = session.Execute(new Request { Action="blueprints",Name="rounded",Offset=6 });
    Require(last.NextOffset == null && last.Ships!.Single().FileId == "handle6");
    var source = new ShipOrder { FileId = "handle6", Name = "Sea trial" };
    Reply Try(params ShipOrder[] orders) => session.Execute(new Request { Action="fleet",Target=page.Target,Orders=orders });
    Require(!Try().Ok && !Try(source, source, source, source, source).Ok);
    Require(!Try(new ShipOrder { FileId="handle6", DesignId="sleek-frigate" }).Ok);
    Require(!Try(new ShipOrder { FileId="handle6", Length=67 }).Ok);
    Require(!Try(new ShipOrder { FileId="missing" }).Ok);
    Require(Try(source,new ShipOrder { DesignId="sleek-frigate" }).Ok);
    Require(Run(session,"build it").Ships!.Length == 2 && board.Files["handle6"].Design.Name == "Sirocco Rounded 6");
});
Check("loopback bridge with two clients and a real main-thread queue", () =>
{
    var path = Path.Combine(Path.GetTempPath(), $"ftdmcp-{Guid.NewGuid():N}");
    using (var listener = new BridgeServer(path))
    {
        var session = NewSession();
        var task = Task.Run(() =>
        {
            var terminal = new LocalClient(path);
            var agent = new LocalClient(path);
            var state = terminal.Send(Commands.Parse("inspect"));
            Require(state.Ok, state.Message);
            var draft = Commands.Parse("deck 4 by 3 wood");
            draft.Target = state.Target;
            var reply = agent.Send(draft);
            Require(reply.Ok, reply.Message);
            var startup = agent.Send(new Request { Action = "startup", Protocol = LiveEdits.Protocol - 1 });
            Require(startup.Ok && startup.BridgeReachable == true && startup.Protocol == LiveEdits.Protocol && startup.DesignerAvailable == true &&
                startup.ModInfo?.PresetCount == Catalog.Designs.Count && startup.Target == null && startup.PreviewId == null);
            var current = terminal.Send(Commands.Parse("inspect"));
            Require(current.PreviewId == reply.PreviewId && current.PreviewId != null);
            var submit = Commands.Parse("build it");
            submit.Target = current.Target;
            submit.PreviewId = current.PreviewId;
            var placed = terminal.Send(submit);
            Require(placed.Ok, placed.Message);
            Require(agent.Send(submit).Message == placed.Message);
            Require(agent.Send(Commands.Parse("inspect")).PreviewId == null);
            var group = agent.Send(new Request { Action="fleet", Target=state.Target, Orders = [
                new ShipOrder { DesignId="sleek-frigate",Name="Sister" },
                new ShipOrder { DesignId="sleek-cruiser",Name="Sister",Requirements=new ShipRequirements { FixedBeam=17 } }
            ] });
            Require(group.Ok && group.MemberRequirements?[1]?.FixedBeam == 17,group.Message);
            var rejected = terminal.Send(new Request { Action="adjust",Adjustment="wider",Member=2,
                Target=group.Target,PreviewId=group.PreviewId });
            Require(!rejected.Ok && rejected.PreviewId == group.PreviewId && rejected.Message.Contains("17"));
            var commit = new Request { Action="apply", Target=group.Target,PreviewId=group.PreviewId };
            var ships = terminal.Send(commit);
            Require(ships.Ok && ships.Ships?.Length == 2 && ships.Ships[0].ShipId != ships.Ships[1].ShipId,ships.Message);
            Require(agent.Send(commit).Ships![0].ShipId == ships.Ships![0].ShipId);
            Require(agent.Send(new Request { Action="ships" }).Ships!.Length == 2);
        });
        var until = Environment.TickCount64 + 12000;
        while (!task.IsCompleted && Environment.TickCount64 < until)
        {
            listener.Pump(session);
            Thread.Sleep(2);
        }
        Require(task.IsCompleted, "Bridge timeout");
        task.GetAwaiter().GetResult();
    }
    Require(!File.Exists(path));
});
if (args.Contains("--speech") && !OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("Strict speech emulation requires Windows.");
if (OperatingSystem.IsWindows())
{
    Check("English voice grammar loads", () =>
    {
        if (OperatingSystem.IsWindows())
        {
            var grammar = Voice.GrammarFor(System.Globalization.CultureInfo.GetCultureInfo("en-US"));
            Require(grammar != null);
        }
    });
    if (args.Contains("--speech") || args.Contains("--speech-if-available"))
    {
        var info = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => OperatingSystem.IsWindows() && r.Culture.TwoLetterISOLanguageName == "en");
        if (info == null && args.Contains("--speech"))
            throw new InvalidOperationException("No English Windows speech recognizer.");
        if (info == null)
            Console.WriteLine("SKIP  Windows speech emulation requires an installed English recognizer.");
        else Check("Windows speech engine accepts the intended command phrases without microphone input", () =>
        {
            if (!OperatingSystem.IsWindows()) return;
            using var engine = new System.Speech.Recognition.SpeechRecognitionEngine(info);
            engine.LoadGrammar(Voice.GrammarFor(info.Culture));
            var phrases = new[] { "extend this deck four meters forward in metal", "make it two meters instead",
                "deck four by three alloy", "build it", "cancel", "undo that", "inspect", "make the bow longer",
                "make it longer", "make it shorter", "make it wider", "make it narrower", "build an armored cruiser",
                "build two sleek frigates", "make ship two longer", "build four new fast battleships", "build three armored submarines",
                "approve this ship", "cancel live edit", "revoke editing" };
            foreach (var text in phrases.Concat(Catalog.Designs.Select(d => $"build a new {d.Style} {d.Class}")))
            {
                var result = engine.EmulateRecognize(text);
                Require(result != null, text);
                var parsed = Commands.Parse(result!.Text);
                var expected = Commands.Parse(text);
                Require(parsed.Action == expected.Action && parsed.DesignId == expected.DesignId &&
                    parsed.Member == expected.Member && parsed.Orders?.Length == expected.Orders?.Length, text);
            }
        });
    }
}
Check("MCP stdio negotiation, discovery and complete demo via tools", () =>
{
    var executable = Environment.GetEnvironmentVariable("FTDMCP_TEST_EXE");
    var start = new ProcessStartInfo(executable ?? "dotnet")
    {
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        UseShellExecute = false
    };
    if (executable == null) start.ArgumentList.Add(typeof(BuilderTools).Assembly.Location);
    start.ArgumentList.Add("mcp");
    start.ArgumentList.Add("--demo");
    using var child = Process.Start(start)!;
    var errors = child.StandardError.ReadToEndAsync();
    try
    {
        int id = 0;
        JsonElement Rpc(string method, object parameters)
        {
            child.StandardInput.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method, @params = parameters }));
            string line = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult()
                ?? throw new Exception("MCP stopped: " + errors.Result);
            using var json = JsonDocument.Parse(line);
            Require(json.RootElement.TryGetProperty("result", out var result), line);
            return result.Clone();
        }
        Reply Call(string name, object arguments)
        {
            var result = Rpc("tools/call", new { name, arguments });
            var text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
            using (var original = JsonDocument.Parse(text))
                Require(JsonElement.DeepEquals(result.GetProperty("structuredContent").GetProperty("reply"), original.RootElement),
                    name + " structured reply differs from its text");
            return JsonSerializer.Deserialize<Reply>(text)!;
        }
        var init = Rpc("initialize",new { protocolVersion = "2025-11-25", capabilities = new {}, clientInfo = new { name = "test", version = "1" } });
        Require(init.TryGetProperty("serverInfo", out _));
        Require(!init.TryGetProperty("instructions", out _), "Stdio should start without a prescribed workflow.");
        child.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var tools=Rpc("tools/list",new {}).GetProperty("tools").EnumerateArray().ToArray();
        Require(tools.Length>=52 && tools.Any(x=>x.GetProperty("name").GetString()=="edit_status"));
        Require(tools.Single(t=>t.GetProperty("name").GetString()=="startup_check")
            .GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        var startup=Rpc("tools/call",new {name="startup_check",arguments=new {}});
        StartupChecks.Ready(startup.GetProperty("structuredContent"),tools.Length);
        Require(tools.Single(t=>t.GetProperty("name").GetString()=="list_schematics")
            .GetProperty("description").GetString()!.StartsWith($"List {Catalog.Designs.Count} "));
        stdioTools=tools.Select(t=>t.GetProperty("name").GetString()!).Order().ToArray();
        Require(stdioTools.Distinct().Count()==stdioTools.Length);
        foreach (var tool in tools)
            foreach (var field in tool.GetProperty("inputSchema").GetProperty("properties").EnumerateObject())
                Require(field.Value.TryGetProperty("description",out var description) && !string.IsNullOrWhiteSpace(description.GetString()),field.Name);
        foreach (string name in new[] { "inspect_selection","refine_selection","release_selection","inspect_damage",
            "inspect_region","inspect_geometry","preview_edit","apply_edit","verify_edit","cancel_preview","undo_edit" })
        {
            var fields=tools.Single(t=>t.GetProperty("name").GetString()==name).GetProperty("inputSchema").GetProperty("properties");
            if (name is "inspect_selection" or "refine_selection" or "release_selection" or "inspect_geometry")
                Require(fields.TryGetProperty("selectionId",out _),name);
            if (name=="inspect_region")
                Require(fields.GetProperty("fit").GetProperty("maxItems").GetInt32()==3 &&
                    fields.GetProperty("mode").GetProperty("enum").EnumerateArray().Any(m=>m.GetString()=="compare") &&
                    fields.TryGetProperty("snapshotId",out _) && fields.TryGetProperty("fields",out _),"map schema");
            if (name is not ("release_selection" or "inspect_geometry"))
                Require(fields.GetProperty("detail").GetProperty("enum").GetArrayLength()>=4,name);
        }
        Require(Rpc("tools/call",new { name="verify_edit",arguments=new {operationId="old",summary=false,detail="full"} })
            .GetProperty("isError").GetBoolean(),"conflicting detail controls");
        Require(tools.Single(t=>t.GetProperty("name").GetString()=="preview_edit").GetProperty("inputSchema")
            .GetProperty("properties").TryGetProperty("selectionId",out _),"saved plan input missing");
        var gone=Rpc("tools/call",new { name="preview_edit",arguments=new {shipId="s",selectionId="plan_gone"} });
        Require(gone.GetProperty("isError").GetBoolean() && gone.GetProperty("content")[0].GetProperty("text").GetString()!
            .Contains("Saved list unavailable"),"missing plan was not reported");
        var badFilter=Rpc("tools/call",new { name="refine_selection",arguments=new {shipId="s",selectionId="sel",
            filter=new { exclud=new[] { "wrong" } }}});
        Require(badFilter.GetProperty("isError").GetBoolean() &&
            badFilter.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("Unsupported selection filter"),
            "unsupported filter dropped silently");
        var broad=Rpc("tools/call",new { name="preview_edit",arguments=new { shipId="s",
            remove=new { selectionId="sel",exclude=new[] { "missing filter step" } }}});
        Require(broad.GetProperty("isError").GetBoolean() &&
            broad.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("Unsupported edit selector"),
            "unexpected preview constraint was ignored");
        var rejected=Rpc("tools/call",new {name="preview_edit",arguments=new {shipId="none"}});
        Require(rejected.GetProperty("isError").GetBoolean(),"A rejected tool call must set MCP isError.");
        var stats=Call("edit_status",new {});
        Require(stats.Ok && stats.Capacity>0 && stats.ModVersion==LiveOptions.Version &&
            stats.ModBuild==LiveOptions.BuildId && stats.Protocol==LiveEdits.Protocol,stats.Message);
        foreach(var name in EngineeringChecks.Tools)
            Require(tools.Count(t=>t.GetProperty("name").GetString()==name)==1,name);
        foreach (var name in new[] { "preview_edit","apply_edit","verify_edit","undo_edit","search_blocks","inspect_region","find_mounts","list_resources","inspect_systems","inspect_ai","inspect_aps","inspect_missiles","check_weapons","combat_telemetry","save_blueprint" })
            Require(tools.Count(t=>t.GetProperty("name").GetString()==name)==1,name);
        var designs = Rpc("tools/call", new { name = "list_schematics", arguments = new {} });
        using var catalog = JsonDocument.Parse(designs.GetProperty("content")[0].GetProperty("text").GetString()!);
        Require(catalog.RootElement.GetArrayLength() == Catalog.Designs.Count);
        foreach (var entry in catalog.RootElement.EnumerateArray())
        {
            string presetId = entry.GetProperty("Id").GetString()!;
            Require(entry.GetProperty("Name").GetString() == Catalog.Find(presetId).Name,presetId);
            if (entry.GetProperty("Class").GetString() == "submarine")
            {
                var review = Rpc("tools/call", new { name = "review_ship", arguments = new { designId = presetId } });
                using var report = JsonDocument.Parse(review.GetProperty("content")[0].GetProperty("text").GetString()!);
                Require(entry.GetProperty("Propellers").GetInt32() == 6 && report.RootElement.GetProperty("Propellers").GetInt32() == 6 &&
                    report.RootElement.GetProperty("EstimatedPropellerPowerAtFullDrive").GetDouble() == 6 * Propulsion.PowerPerPropeller, presetId);
            }
        }
        var state = Call("inspect_construct",new {});
        Require(state.Ok && state.Target != null, state.Message);
        var target = state.Target;
        var requirements = new { fixedBeam = 17, maxPumps = 1, minPadDiameter = 7 };
        Require(Call("review_ship", new { designId = "sleek-cruiser", requirements }).Ok);
        Require(!Call("review_ship", new { designId = "sleek-cruiser", requirements = new { maxPumps = 0 } }).Ok);
        Require(!Call("review_ship", new { designId = "sleek-cruiser", requirements = new { minPadDiameter = 9 } }).Ok);
        var locked = Call("preview_ship", new { target, designId = "sleek-cruiser", requirements });
        Require(locked.Ok && locked.PreviewId != null, locked.Message);
        var lengthened = Call("adjust_ship", new { target, previewId = locked.PreviewId, adjustment = "longer" });
        Require(lengthened.Ok, lengthened.Message);
        var refused = Call("adjust_ship", new { target, previewId = lengthened.PreviewId, adjustment = "wider" });
        Require(!refused.Ok && refused.Message.Contains("17"), refused.Message);
        Require(Call("inspect_construct",new {}).PreviewId == lengthened.PreviewId);
        Require(Call("cancel_preview",new { target, previewId = lengthened.PreviewId }).Ok);
        var hull = Call("preview_ship", new { target, designId = "sleek-cruiser" });
        Require(hull.Ok && !hull.Preview!.Contains("Mistral"), hull.Message);
        var wider = Call("adjust_ship", new { target, previewId = hull.PreviewId, adjustment = "wider" });
        Require(wider.Ok && wider.Preview!.Contains("109 by 19"), wider.Message);
        Require(!Call("apply_build", new { target, previewId = hull.PreviewId }).Ok);
        var spawned = Call("apply_build", new { target, previewId = wider.PreviewId });
        Require(spawned.Ok && hull.Preview!.StartsWith(spawned.Ships!.Single().Name + ","));
        var pending = Call("preview_deck", new { target, length = 4, width = 3 });
        Require(pending.Ok && pending.PreviewId != null, pending.Message);
        Require(Call("apply_build", new { target, previewId = pending.PreviewId }).Ok);
        Require(Call("undo_build", new { target }).Ok);
        var ships = new[] {
            new { designId = "sleek-frigate", name = "Twin" },
            new { designId = "sleek-frigate", name = "Twin" },
            new { designId = "armored-cruiser", name = "Control" }
        };
        var five = Enumerable.Repeat(new { designId="sleek-frigate" },5).ToArray();
        Require(!Call("preview_fleet",new {target,ships=five}).Ok);
        var large = Call("preview_fleet",new {target,ships=five,@override=true});
        Require(large.Ok && large.LimitsOverridden && large.PreviewBlocks > 0,large.Message);
        var revised = Call("adjust_ship",new {target,previewId=large.PreviewId,member=5,adjustment="longer"});
        Require(revised.Ok && revised.LimitsOverridden && System.Text.RegularExpressions.Regex.IsMatch(revised.Preview!,@"5\. (?!Sirocco)[\w -]+ 67x11"));
        Require(Call("cancel_preview",new {target,previewId=revised.PreviewId}).Ok);
        Require(!Call("preview_fleet",new {target,ships=five}).Ok);
        var fleet = Call("preview_fleet", new { target, ships });
        Require(fleet.Ok && fleet.Preview!.Contains("Twin 57x11"), fleet.Message);
        var revision = Call("adjust_ship", new { target, previewId = fleet.PreviewId, member = 2, adjustment = "longer" });
        Require(revision.Ok && revision.Preview!.Contains("1. Twin 57x11") && revision.Preview.Contains("2. Twin 67x11"), revision.Message);
        Require(!Call("apply_build",new { target, previewId = fleet.PreviewId }).Ok);
        Require(Call("apply_build",new { target, previewId = revision.PreviewId }).Ok);
        var copies = Call("list_ships",new {}).Ships!.Where(s => s.Name == "Twin").ToArray();
        Require(Call("inspect_construct",new {}).Ships!.Count(s=>s.Name=="Twin") == 2);
        Require(copies.Length == 2 && copies[0].ShipId != copies[1].ShipId && copies[0].Blocks != copies[1].Blocks);
        var shipId = copies[1].ShipId;
        Require(!Call("select_ship",new {target,shipId="invalid",build=true}).Ok);
        var selected = Call("select_ship",new {target,shipId,build=true,cell=new[]{1,2,3}});
        Require(selected.Ok && selected.Target != target,selected.Message);
        Require(Call("inspect_ship",new {shipId}).Ships!.Single().Selected);
        foreach (var source in new[]{"inspect_construct","list_ships"})
            Require(Call(source,new {}).CurrentShip is { Name: "Twin" } current && current.ShipId == shipId,source);
        Require(!Call("preview_deck",new {target,length=1}).Ok);
        var snapshot = Call("preview_fleet",new {target=selected.Target,ships=new[]{new {shipId,name="Revision B"}}});
        Require(snapshot.Ok && snapshot.Preview!.Contains("Revision B"), snapshot.Message);
        Require(!Call("adjust_ship",new {target=selected.Target, previewId=snapshot.PreviewId,adjustment="longer"}).Ok);
        Require(Call("apply_build",new {target=selected.Target,previewId=snapshot.PreviewId}).Ok);
        Require(Call("list_ships",new {}).Ships!.Single(s=>s.Name=="Revision B").Blocks == copies[1].Blocks);
        var deck = Call("preview_deck",new {target=selected.Target,shipId=copies[0].ShipId,cell=new[]{0,1,3},length=8});
        Require(deck.Ok && deck.Target != selected.Target,deck.Message);
        Require(!Call("apply_build",new {target=selected.Target,previewId=deck.PreviewId}).Ok);
        Require(Call("apply_build",new {target=deck.Target,previewId=deck.PreviewId}).Ok);
        var twins = Call("list_ships",new {query="twin"}).Ships!;
        Require(twins.Length == 2 && twins[0].Blocks == copies[0].Blocks+2 && twins[1].Blocks == copies[1].Blocks);
        var newer = Call("preview_fleet",new {target=deck.Target,ships=new[]{new {shipId=twins[0].ShipId,name="Revision C"}}});
        var duplicate = Call("apply_build",new {target=deck.Target,previewId=newer.PreviewId});
        Require(duplicate.Ships!.Single().Blocks == twins[0].Blocks);
        Require(Call("undo_build",new {target=deck.Target}).Ok);
        Require(Call("inspect_ship",new {shipId=duplicate.Ships![0].ShipId}).Ships!.Single().Blocks == twins[0].Blocks);
        var testShip=twins[0].ShipId;
        var bulk=Call("preview_edit",new { shipId=testShip,remove=new { cells=new[]{new[]{1,0,0}} } });
        Require(!bulk.Ok && bulk.Message.Contains("matching live Designer"),bulk.Message);
        int[] min=[1,0,0],max=[1,1,1],destination=[3,0,0];
        foreach (string name in EngineeringChecks.Tools)
        {
            object input=name switch
            {
                "describe_block"=>new { block="Vehicle Controller" },
                "configure_vehicle"=>new { shipId=testShip, vehicleProfile="surface_ship" },
                "fit_propulsion"=>new { shipId=testShip,cell=destination },
                "fair_hull" or "mirror_edit"=>new { shipId=testShip,min,max },
                "move_assembly"=>new { shipId=testShip,min,max,destination },
                "replace_assembly"=>new { shipId=testShip,min,max,destination,block="Wood Block" },
                "capture_assembly"=>new { shipId=testShip,min,max,name="Radio" },
                "stamp_assembly"=>new { shipId=testShip,destination,name="Radio" },
                "design_brief"=>new { shipId=testShip,mode="set",brief=new { repairBots=8,clearCells=new[]{min} } },
                _=>new { shipId=testShip }
            };
            var offline=Call(name,input);
            Require(!offline.Ok && offline.Message.Contains("live "+LiveOptions.Version),name+" "+offline.Message);
        }
        foreach (var tool in new[]{"inspect_missiles","inspect_ai","check_weapons","combat_telemetry"})
        {
            var offline=Call(tool,new { shipId=testShip });
            Require(!offline.Ok && offline.Message.Contains("live "+LiveOptions.Version),tool);
        }
        var config=Call("inspect_aps",new { shipId=testShip,settings=new { desiredGauge="0.03", barrelCount="6" } });
        Require(!config.Ok && config.Message.Contains("live "+LiveOptions.Version),config.Message);
        var deniedSave=Call("save_blueprint",new { shipId=testShip,name="Basalt v2" });
        Require(!deniedSave.Ok && deniedSave.Message.Contains("confirmSave"),deniedSave.Message);
        var deniedOver=Call("save_blueprint",new { shipId=testShip });
        Require(!deniedOver.Ok && deniedOver.Message.Contains("confirmSave"),deniedOver.Message);
        var offlineSave=Call("save_blueprint",new { shipId=testShip,name="Basalt v2",confirmSave=true });
        Require(!offlineSave.Ok && offlineSave.Message.Contains("live "+LiveOptions.Version),offlineSave.Message);
        var mounts=Call("find_mounts",new {shipId=twins[0].ShipId});
        Require(mounts.Suggested is {Length:2},mounts.Message);
        var chunk=Call("preview_edit",new {shipId=testShip,operationId="stage-demo",part=0,parts=2,
            operations=mounts.Suggested!.Take(1).ToArray()});
        Require(chunk.Ok && chunk.Staged==1 && chunk.PreviewId==null,chunk.Message);
        var upload=Rpc("tools/call",new {name="verify_edit",arguments=new {operationId="stage-demo"}})
            .GetProperty("structuredContent");
        Require(upload.GetProperty("status").GetString()=="uploading" && upload.GetProperty("shipId").GetString()==testShip &&
            upload.GetProperty("operationId").GetString()=="stage-demo" && upload.GetProperty("nextPart").GetInt32()==1 &&
            upload.GetProperty("parts").GetInt32()==2 && !upload.TryGetProperty("previewId",out _),"missing upload progress");
        Require(Call("cancel_preview",new {shipId=testShip,operationId="stage-demo"}).Ok);
        var livePreview=Call("preview_edit",new {shipId=twins[0].ShipId, operations=mounts.Suggested});
        Require(livePreview.Ok && livePreview.PreviewId!=null && livePreview.Receipt?.Steps.Length==2,livePreview.Message);
        var operationId=livePreview.Receipt!.OperationId;
        var applyLive=Call("apply_edit",new { shipId=twins[0].ShipId, operationId, previewId=livePreview.PreviewId,confirmSession=true });
        Require(applyLive.Receipt?.Status=="verified",applyLive.Message);
        Require(Call("verify_edit",new {operationId}).Receipt?.Steps.All(step=>step.Status=="verified")==true);
        Require(Call("inspect_ship",new {shipId=twins[0].ShipId}).Ships!.Single().Blocks==copies[0].Blocks+2);
        Require(Call("inspect_ship",new {shipId=twins[1].ShipId}).Ships!.Single().Blocks==copies[1].Blocks);
        var reverse=Call("undo_edit",new {shipId=twins[0].ShipId,originalId=operationId,operationId="reverse-demo"});
        Require(reverse.Receipt?.Status=="reversed",reverse.Message);
        Require(Call("inspect_ship",new {shipId=twins[0].ShipId}).Ships!.Single().Blocks==copies[0].Blocks);
        Require(Call("cancel_preview",new {shipId=twins[0].ShipId,revoke=true}).Ok);

        // Complete the entire scenario before requesting any guidance.
        var skill = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "SKILL.md"));
        int headerEnd = Array.IndexOf(skill, "---", 1);
        Require(skill[0] == "---" && headerEnd > 1, "Builder skill metadata missing.");
        builderGuide = string.Join("\n", skill.Skip(headerEnd + 1)).Trim();
        var claude = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "claude", "SKILL.md"));
        Require(claude.Take(headerEnd + 1).SequenceEqual(skill.Take(headerEnd + 1)), "Claude Code skill metadata differs from the shared skill.");
        var unknown = System.Text.RegularExpressions.Regex.Matches(builderGuide, "`([a-z]+(?:_[a-z]+)+)`")
            .Select(m => m.Groups[1].Value).Except(stdioTools).ToArray();
        Require(unknown.Length == 0, $"Builder guide names unknown tools: {string.Join(", ", unknown)}");
        var resources = Rpc("resources/list", new {}).GetProperty("resources").EnumerateArray();
        var guide = resources.Single(r => r.GetProperty("uri").GetString() == guideUri);
        Require(guide.GetProperty("mimeType").GetString() == "text/markdown");
        var page = Rpc("resources/read", new { uri = guideUri }).GetProperty("contents")[0];
        Require(builderGuide.Length > 0 && page.GetProperty("text").GetString() == builderGuide,
            "Stdio should serve the builder guide on demand.");
        Require(tools.Single(t => t.GetProperty("name").GetString() == "builder_guide")
            .GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        var guideCall = Rpc("tools/call", new { name = "builder_guide", arguments = new {} });
        Require(guideCall.GetProperty("content")[0].GetProperty("text").GetString() == builderGuide,
            "The builder_guide tool and resource differ over stdio.");
        child.StandardInput.Close();
        Require(child.WaitForExit(5000) && child.ExitCode == 0);
    }
    finally
    {
        if (!child.HasExited) child.Kill();
        if (child.ExitCode != 0) Console.Error.WriteLine(errors.Result);
    }
});
Check("Concurrent shared MCP clients, disconnect, idle shutdown and cold restart",
    ()=>SharedHostChecks.Run(stdioTools).GetAwaiter().GetResult());
Check("Startup across offline and reconnected stdio clients", () => StartupChecks.Stdio().GetAwaiter().GetResult());
if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("FTDMCP_TEST_EXE") is string published)
    Check("Windows keeps the running single-file bundle available until shutdown",
        () => StartupChecks.Bundle(published).GetAwaiter().GetResult());
if (args.Contains("--http") || args.Contains("--http-live"))
{
    bool live = args.Contains("--http-live");
    Check($"MCP HTTP discovery and read-only {(live ? "live" : "demo")} inspection",
        () => VerifyHttp(live).GetAwaiter().GetResult());
    Check("Startup across offline and reconnected HTTP clients", () => VerifyHttp(false,true).GetAwaiter().GetResult());
}
// Some clients show only structuredContent. Read every row from there, as they would.
async Task StructuredReplies(McpClient client, string target, CancellationToken ct)
{
    async Task<JsonElement> Call(string name, Dictionary<string,object?> arguments)
    {
        var result = await client.CallToolAsync(name, arguments, cancellationToken: ct);
        using var text = JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text);
        var structured = result.StructuredContent!.Value.GetProperty("reply");
        Require(JsonElement.DeepEquals(structured, text.RootElement), name + " structured reply differs from its text over HTTP");
        Require(structured.GetProperty("Ok").GetBoolean(), name + " " + structured.GetProperty("Message").GetString());
        return structured;
    }
    var blocks = await Call("search_blocks", new() { ["query"] = "alloy" });
    Require(blocks.GetProperty("Data")[0].GetProperty("Id").GetString() == VesselPlans.Twin.ToString(), "HTTP lost block rows");
    Require((await Call("list_blueprints", new())).TryGetProperty("Ships", out _), "HTTP lost the blueprint list");
    var hull = await Call("preview_ship", new() { ["target"] = target, ["designId"] = "sleek-cruiser" });
    await Call("apply_build", new() { ["target"] = target, ["previewId"] = hull.GetProperty("PreviewId").GetString() });
    var ships = (await Call("list_ships", new())).GetProperty("Ships");
    Require(ships.GetArrayLength() == 1, "HTTP lost ship rows");
    var shipId = ships[0].GetProperty("ShipId").GetString();
    var plan = (await Call("find_mounts", new() { ["shipId"] = shipId })).GetProperty("Suggested");
    Require(plan.GetArrayLength() > 0, "HTTP lost the suggested plan");
    var preview = await Call("preview_edit", new() { ["shipId"] = shipId, ["operations"] = plan });
    Require(preview.GetProperty("Receipt").GetProperty("Steps").GetArrayLength() == plan.GetArrayLength(), "HTTP lost receipt steps");
}
async Task VerifyHttp(bool live, bool fixture=false)
{
    var exe = fixture ? null : Environment.GetEnvironmentVariable("FTDMCP_TEST_EXE");
    var start = new ProcessStartInfo(exe ?? "dotnet")
    {
        RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        UseShellExecute = false
    };
    if (fixture)
    {
        start.ArgumentList.Add(typeof(StartupChecks).Assembly.Location);
        start.ArgumentList.Add("--startup-fixture");
        start.ArgumentList.Add("http");
    }
    else
    {
        if (exe == null) start.ArgumentList.Add(typeof(BuilderTools).Assembly.Location);
        start.ArgumentList.Add("mcp");
        start.ArgumentList.Add("--http");
        if (!live) start.ArgumentList.Add("--demo");
    }
    using var child = Process.Start(start)!;
    var errors = child.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
    var ct = timeout.Token;
    try
    {
        const string host = "http://127.0.0.1:26865";
        // Ensure our process owns the port before making any requests.
        while (true)
        {
            var line = await child.StandardOutput.ReadLineAsync(ct);
            if (line == null) throw new Exception("HTTP server stopped: " + await errors);
            if (line.Contains("Now listening on: " + host)) break;
        }
        var output = child.StandardOutput.ReadToEndAsync();
        var endpoint = new Uri(host + "/mcp");
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var browser = new HttpRequestMessage(HttpMethod.Get, endpoint);
        browser.Headers.Add("Origin", "https://example.org");
        using var rejected = await http.SendAsync(browser, ct);
        Require(rejected.StatusCode == System.Net.HttpStatusCode.Forbidden);
        if (fixture)
        {
            for (int i=0; i<2; i++)
            {
                await using var session = new HttpClientTransport(new() { Endpoint = endpoint }, http);
                await using var connection = await McpClient.CreateAsync(session, cancellationToken: ct);
                await StartupChecks.Sequence(connection, ct);
            }
            return;
        }
        await using var transport = new HttpClientTransport(new() { Endpoint = endpoint }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
        Require(string.IsNullOrEmpty(client.ServerInstructions), "HTTP should start without a prescribed workflow.");
        var tools = await client.ListToolsAsync(cancellationToken: ct);
        Require(tools.Select(t=>t.Name).Order().SequenceEqual(stdioTools),"HTTP and stdio discovery differ.");
        if (!live)
        {
            var startup = await client.CallToolAsync("startup_check", cancellationToken: ct);
            StartupChecks.Ready(startup.StructuredContent!.Value, tools.Count);
        }
        var result = await client.CallToolAsync("inspect_construct", cancellationToken: ct);
        var reply = JsonSerializer.Deserialize<Reply>(((TextContentBlock)result.Content[0]).Text)!;
        Require(reply.Ok && reply.Target != null, reply.Message);
        Console.WriteLine(reply.Message + " " + reply.Marker);
        // Only the offline demo may spawn and edit ships.
        if (!live) await StructuredReplies(client, reply.Target!, ct);
        var fleet = await client.CallToolAsync("list_schematics", cancellationToken: ct);
        using var json = JsonDocument.Parse(((TextContentBlock)fleet.Content[0]).Text);
        Require(json.RootElement.GetArrayLength() == Catalog.Designs.Count);
        var guide = await client.ReadResourceAsync(guideUri, cancellationToken: ct);
        Require(guide.Contents.Single() is TextResourceContents content && content.Text == builderGuide,
            "HTTP and stdio builder guides differ.");
        var guideCall = await client.CallToolAsync("builder_guide", cancellationToken: ct);
        Require(guideCall.Content.Single() is TextContentBlock guideText && guideText.Text == builderGuide,
            "The builder_guide tool and resource differ over HTTP.");
    }
    finally
    {
        if (!child.HasExited) child.Kill();
        await child.WaitForExitAsync();
    }
}
Check("portable mod compiler with Unity modules and compile-only FtD fixture", () =>
{
    string root = AppContext.BaseDirectory;
    var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
    var files = platform.Where(path => Path.GetDirectoryName(path) == Path.GetDirectoryName(typeof(object).Assembly.Location))
        .Concat(Directory.GetFiles(Path.Combine(root, "refs"), "Unity*.dll"))
        .Distinct().ToList();
    var refs = files.Select(path => MetadataReference.CreateFromFile(path)).ToList();
    Check("Discovery, review and startup with alternate or invalid embedded catalogs",
        () => StartupChecks.CatalogVariants(refs));
    var source = File.ReadAllText(Path.Combine(root, "FtDApi.fixture"));
    var fixture = CSharpCompilation.Create("TestOnlyFtd", [CSharpSyntaxTree.ParseText(source)], refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    using var stub = new MemoryStream();
    var emitted = fixture.Emit(stub);
    Require(emitted.Success, string.Join("\n", emitted.Diagnostics));
    refs.Add(MetadataReference.CreateFromImage(stub.ToArray()));
    var output = ModPack.Compile(refs);
    Require(output.Length > 0);
    Check("ship ID invalidation, native removal planning, APS bounds, apply, readback and undo",() =>
        AdapterChecks.Run(stub.ToArray(),output,files));
    if (Environment.GetEnvironmentVariable("FTDMCP_TEST_EXE") is not string exe) return;
    // Smoke-test the single-file app's embedded sources and manifests in an isolated scratch directory.
    var scratch = Directory.CreateTempSubdirectory("ftdmcp-fixture-").FullName;
    var package = Path.Combine(scratch, "test-output");
    try
    {
        foreach (var file in files)
            File.Copy(file, Path.Combine(scratch, Path.GetFileName(file)));
        File.WriteAllBytes(Path.Combine(scratch, "Ftd.dll"), stub.ToArray());
        foreach (var name in new[] { "Modding", "Core" })
        {
            var empty = CSharpCompilation.Create(name, references: refs,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Require(empty.Emit(Path.Combine(scratch, name + ".dll")).Success);
        }
        using var proc = Process.Start(new ProcessStartInfo(exe)
        {
            ArgumentList = { "pack", scratch, package },
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        var errors = proc.StandardError.ReadToEndAsync();
        Require(proc.WaitForExit(20000), "Portable compiler timeout");
        Require(proc.ExitCode == 0, errors.Result);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(package, "plugin.json")));
        Require(json.RootElement.GetProperty("filename").GetString() == "FtdMcp.Mod.dll");
        Require(json.RootElement.GetProperty("version").GetString() == LiveOptions.Version,"Packaged mod version mismatch");
        Require(Directory.GetFiles(package).Select(Path.GetFileName).Order().SequenceEqual(
            new[] { "FtdMcp.Mod.dll","header.header","plugin.json" }.Order()), "Unexpected files in the mod package");
        Require(File.Exists(Path.Combine(package, "header.header")));
        Require(new FileInfo(Path.Combine(package, "FtdMcp.Mod.dll")).Length > 0);
    }
    finally
    {
        foreach (string folder in new[] { package, scratch })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
    }
});
Console.WriteLine($"{passed} checks passed.");
