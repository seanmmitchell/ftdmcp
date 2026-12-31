using FtdMcp.Core;
using System.Text.Json;

namespace FtdMcp.Host;

// Offline smoke test for the shared MCP and approval path. This does not simulate FtD physics.
public sealed partial class DemoDesigner : ILivePort, IIndependentEditPort
{
    bool IIndependentEditPort.CanBatch(EditOp op,EditStep check) =>
        op.Action=="place" && Deck.Materials.ContainsKey(op.Block??"");
    private LiveEdits? edits;
    public LiveEdits Live => edits ??=new LiveEdits(this,new ReceiptStore(null));
    public Reply? Route(Request request) => request.RequestHost ? Reply.Fail("Host proposals require multiplayer Designer.") : null;
    public void Describe(Reply reply) { }
    string ILivePort.Actor => Active ? player : "";
    string ILivePort.Name(string ship) => Ship(ship).Design.Name;
    private ShipDraft Ship(string id) => Active && board.Fleet.TryGetValue(id,out var draft) ? draft :
        throw new ArgumentException("Choose a live demo ship.");
    string? ILivePort.Denied(string ship) => !Active || !board.Fleet.ContainsKey(ship) ? "Ship is gone." : null;
    private static (int,int,int) AtCell(EditOp op) => (op.Cell[0],op.Cell[1],op.Cell[2]);
    private readonly Dictionary<string,EditOp> pieces=new();
    private static bool Twin(string? label) => label==VesselPlans.Twin.ToString() ||
        label is "Twin 40mm Mk-H" or "40mm Twin AA Gun";

    Reply ILivePort.Read(Request r)
    {
        if (LiveEdits.IsEngineering(r.Action) || r.Action is "save_blueprint" or "combat_telemetry" or "inspect_ai" or "inspect_aps" or "inspect_missiles" or "check_weapons")
            return Reply.Fail($"This tool requires a live {LiveOptions.Version} Designer session. Offline demo does not simulate native systems or save vehicles.");
        var answer=Reply.Success("Offline example. No in-game telemetry.");
        object data;
        if (r.Action=="search_blocks")
            data=new[] { new { Name="Twin 40mm Mk-H", Id=VesselPlans.Twin, Cost=1000 } };
        else
        {
            var s=Ship(r.ShipId!);
            var g=board.Grids[s.Id];
            if (r.Action=="find_mounts" || r.Plan=="twin_aa")
            {
                answer.Suggested=s.Design.Mounts.Where(m=>m.Diameter>=5).Select(m=>
                {
                    int z=m.Z-s.Design.Length/2;
                    return VesselPlans.Place("pad"+m.Z,VesselPlans.Twin,[0,1,z],z<0?2:0);
                }).Where(op=>!g.Blocks.ContainsKey(AtCell(op))).ToArray();
                data=new { Count=answer.Suggested.Length };
            }
            else if (r.Action=="inspect_region")
            {
                var min=r.Min??r.Cell??throw new ArgumentException("Choose a cell or bounds.");
                var max=r.Max??min;
                VesselPlans.Volume(min,max);
                data=g.Blocks.Where(k=>k.Key.X>=min[0] && k.Key.X<=max[0] && k.Key.Y>=min[1] &&
                    k.Key.Y<=max[1] && k.Key.Z>=min[2] && k.Key.Z<=max[2]).Select(k=>
                    new { Cell=new[]{k.Key.X,k.Key.Y,k.Key.Z}, Added=pieces.GetValueOrDefault(k.Value) }).ToArray();
            }
            else data=new { Ship=s.Design.Name, AddedBlocks=g.Added.Count, Demo=true };
        }
        answer.DataJson=JsonSerializer.Serialize(data);
        return answer;
    }

    EditStep ILivePort.Check(string ship,EditOp op,string key, ShipRequirements? limits)
    {
        var g=board.Grids[Ship(ship).Id];
        if (op.Action!="place" || (!Twin(op.Block) && !Deck.Materials.ContainsKey(op.Block??"")))
            return new EditStep { Message="Demo supports placing the twin gun or one metal, wood or alloy block." };
        if (g.Blocks.ContainsKey(AtCell(op))) return new EditStep { Message="Occupied." };
        return new EditStep { Status="ready", Cost=Twin(op.Block)?1000:1, Reversible=true, Cells=[op.Cell] };
    }

    EditStep ILivePort.Submit(string ship, EditOp op,string key)
    {
        var g=board.Grids[ship];
        g.Blocks.Add(AtCell(op),key);
        pieces.Add(key,op);
        g.Added.Add(key,1);
        return new EditStep { Status="pending" };
    }

    EditStep ILivePort.Verify(string ship,EditOp op,string key) =>
        new() { Status=board.Grids[ship].Blocks.GetValueOrDefault(AtCell(op))==key ? "verified" : "unknown",Reversible=true };

    EditStep ILivePort.Undo(string ship,EditOp op,string key)
    {
        var g=board.Grids[ship];
        if (g.Blocks.GetValueOrDefault(AtCell(op))!=key || !pieces.Remove(key))
            return new EditStep { Status="skipped", Message="The block has changed." };
        g.Blocks.Remove(AtCell(op));
        g.Added.Remove(key);
        return new EditStep { Status="reversed" };
    }
}
