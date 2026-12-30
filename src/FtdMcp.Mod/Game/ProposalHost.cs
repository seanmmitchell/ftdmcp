using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class ProposalChannel
{
    // One request per nonce, permanently bound to the original peer and ship.
    // No proposal packet can apply, confirm, undo, cancel, choose the host ID or grant access.
    private void ReceiveHost(Incoming m,float now)
    {
        if (!exchanges.TryGetValue(m.Ticket,out var e))
        {
            if (m.Kind!=Hello || m.Nonce!=Guid.Empty || exchanges.Count>=32 ||
                exchanges.Values.Count(x=>x.Peer==m.Peer)>=8 ||
                exchanges.Values.Count(x=>x.Peer==m.Peer && x.Preview!=null)>=2 ||
                exchanges.Values.Count(x=>x.Peer==m.Peer && x.Payload==null)>=2) return;
            var ship = m.Endpoint.Ship;
            if (Authority.DeniedForShip(ship)!=null || directory.IdFor(ship) is not string id) return;
            e=new Exchange { Ticket=m.Ticket, Nonce=Guid.NewGuid(), Peer=m.Peer, Endpoint=m.Endpoint, HardStop=now+600f,
                ShipId=id, OperationId=Guid.NewGuid().ToString("N"), Expiry=now+15f };
            exchanges.Add(e.Ticket,e);
        }
        if (m.Peer!=e.Peer || m.Endpoint!=e.Endpoint || now>=e.Expiry) return;
        if (m.Kind==Hello && e.Payload==null)
        {
            Send(e.Endpoint,e.Peer,Challenge,e.Ticket,e.Nonce);
            return;
        }
        if (m.Nonce!=e.Nonce || m.Kind is not (Propose or Poll) || !Active(e)) return;
        if (m.Kind==Propose && e.Payload==null)
        {
            var plan=Decode<Plan>(m.Payload);
            if (plan?.Operations==null || plan.Operations.Length is <1 or >MaxSteps || Authority.DeniedForShip(e.Endpoint.Ship)!=null)
                return;
            e.Payload=m.Payload;
            e.Expiry=now+120f;
            // Keep one clear approval target. A remote draft never replaces a local review.
            if (!live.Ghosts().Any())
            {
                string display=new string((m.Peer.DisplayName??"").Where(c=>char.IsLetterOrDigit(c)||c==' ').Take(24).ToArray());
                string requester="guest #"+m.Peer.UniqueId+" "+display;
                var preview=live.Execute(new Request
                {
                    Protocol=LiveEdits.Protocol, Action="preview_edit", Requester=requester.Trim(),
                    ShipId=e.ShipId, OperationId=e.OperationId, Operations=plan.Operations,
                    Requirements=plan.Requirements, Budget=plan.Budget
                });
                if (preview.Ok) e.Preview=preview.PreviewId;
            }
            if (e.Preview==null) e.Answer=Reply.Fail("Host preview unavailable.");
        }
        else if (m.Kind!=Poll || e.Payload==null || now<e.Next) return;
        e.Next=now+.4f;
        var result=e.Answer??live.Execute(new Request
        {
            Protocol=LiveEdits.Protocol, Action="verify_edit", ShipId=e.ShipId, OperationId=e.OperationId
        });
        if (result.Receipt?.Status is not ("preview" or "preparing"))
        {
            e.Preview=null;
            e.Accepted=result.Receipt?.Status is "pending" or "waiting_materials";
            if (e.Accepted) e.Expiry=Math.Min(e.HardStop,now+120f);
        }
        // Allowlist receipt fields. Host IDs, review tokens, revisions, approval and
        // undo capability never travel to a guest, even when verification failed.
        var receipt=new EditReceipt
        {
            Status=result.Receipt?.Status??(e.Answer==null?"cancelled":"skipped"),
            Recoveries=result.Receipt?.Recoveries??0,
            Total=result.Receipt?.Steps.Length??0,
            Steps=result.Receipt?.Steps.Select(step=>new EditStep
            {
                Key=step.Key, Status=step.Status, Cost=step.Cost, Charged=step.Charged,
                Recovery=step.Recovery==null?null:ReportText(step.Recovery,80),
                Message=ReportText(step.Message,112)
            }).ToArray()??Array.Empty<EditStep>()
        };
        if (e.Preview==null && !e.Accepted)
        {
            e.Answer=new Reply { Receipt=receipt };
            exchanges.Retire(e.Ticket,LiveOptions.Current.HistoryLimit);
        }
        byte[] payload;
        try { payload=Encode(receipt); }
        catch (ArgumentException)
        {
            // Worst-case escaping can exceed 12 KiB. Always return scoped
            // results and recovery counts instead of silently losing the reply.
            foreach (var step in receipt.Steps)
            {
                step.Message="";
                if (step.Recovery!=null) step.Recovery="See host report.";
            }
            payload=Encode(receipt);
        }
        Send(e.Endpoint,e.Peer,Report,e.Ticket,e.Nonce,payload);
    }

    private static string ReportText(string? text,int length) =>
        new string((text??"").Where(ch=>!char.IsSurrogate(ch) && !char.IsControl(ch)).Take(length).ToArray());
}
