using System.Runtime.Serialization;
using BrilliantSkies.Core;
using FtdMcp.Core;
using NetInfrastructure;
using UnityEngine;

namespace FtdMcp.Mod;

// A guest may offer a plan. Only an explicit local host confirmation can turn it
// into a host-owned edit. Never deserialize an RPC into a general bridge request.
internal sealed partial class ProposalChannel(FleetDirectory directory, LiveEdits live)
{
    [DataContract]
    private sealed class Plan
    {
        [DataMember] public EditOp[]? Operations;
        [DataMember] public ShipRequirements? Requirements;
        [DataMember] public double? Budget;
    }

    private sealed class Exchange
    {
        public Guid Ticket, Nonce;
        public Endpoint Endpoint = null!;
        public IConnectionData Peer = null!;
        public string ShipId = "", OperationId = "";
        public string? Preview;
        public byte[]? Payload;
        public float Expiry, Next, HardStop;
        public bool Accepted;
        public Reply? Answer;
    }

    private readonly ProposalBook<Exchange> exchanges = new();
    private readonly Authority seat = new();
    private string actor = "";
    private float sweep;

    private bool Active(Exchange e) => Current(e.Endpoint,e.Peer) &&
        string.Equals(directory.IdFor(e.Endpoint.Ship),e.ShipId,StringComparison.Ordinal);

    // Stop only this peer's request. Work already submitted to FtD still verifies.
    private void Withdraw(Exchange e)
    {
        if (e.Preview == null && !e.Accepted) return;
        live.Execute(new Request { Action="cancel_edit", Protocol=LiveEdits.Protocol, OperationId=e.OperationId,
            PreviewId=e.Accepted ? null : e.Preview, ShipId=e.ShipId });
        e.Preview = null;
        e.Accepted = false;
    }

    internal void Reset()
    {
        foreach (var e in exchanges.Values) Withdraw(e);
        exchanges.Clear();
        lock (incoming) incoming.Clear();
        actor = "";
        seat.Reset();
        nextShip = 0;
        sweep = 0;
    }

    private bool InSession()
    {
        if (!Net.IsConnected || !GAME_STATE.HasTeam)
        {
            if (actor.Length!=0) Reset();
            return false;
        }
        var now = seat.Actor;
        if (actor.Length!=0 && now!=actor) { Reset(); now=seat.Actor; }
        actor=now;
        return actor.Length!=0;
    }

    internal void Tick()
    {
        if (!InSession()) return;
        if (Net.IsServer) Discover();
        float now = Time.unscaledTime;
        Incoming? message;
        lock (incoming) message = incoming.Count>0 ? incoming.Dequeue() : null;
        if (message!=null)
        {
            try
            {
                if (Current(message.Endpoint,message.Peer))
                {
                    if (Net.IsServer) ReceiveHost(message,now);
                    else if (Net.IsClient) ReceiveGuest(message,now);
                }
            }
            catch (Exception) { /* Drop invalid, oversized or stale packets without touching other edits. */ }
        }
        if (now<sweep && !exchanges.Values.Any(x=>x.Accepted)) return;
        sweep=now+.25f;
        foreach (var e in exchanges.Values.ToArray())
        {
            if (Net.IsServer)
            {
                if (now>=e.Expiry || !Current(e.Endpoint,e.Peer) ||
                    ((e.Preview!=null || e.Accepted) && Authority.DeniedForShip(e.Endpoint.Ship)!=null))
                {
                    Withdraw(e);
                    exchanges.Remove(e.Ticket);
                }
            }
            else if (now>=e.Next && (e.Answer==null || e.Answer.Receipt?.Status is
                "preview" or "preparing" or "pending" or "waiting_materials"))
            {
                if (now>=e.Expiry || now>=e.HardStop || !Current(e.Endpoint,e.Peer))
                    e.Answer=GuestReply(e,new EditReceipt { Status=e.Nonce==Guid.Empty ? "skipped" : "unknown" });
                else
                {
                    try { RequestStatus(e,now); }
                    catch (Exception) { e.Answer=GuestReply(e,new EditReceipt { Status="unknown" }); }
                }
                if (e.Answer?.Receipt?.Status is "skipped" or "unknown")
                    exchanges.Retire(e.Ticket,LiveOptions.Current.HistoryLimit);
            }
        }
    }

    internal Reply? Route(Request request)
    {
        request.Requester=null;
        try
        {
            if (!InSession())
                return request.RequestHost ? Reply.Fail("Join multiplayer Designer with the matching mod on both seats.") : null;
            var e = exchanges.Find(x=>x.OperationId==request.OperationId);
            if (e==null && Net.IsClient && request.OperationId is string prior && exchanges.WasIssued(prior))
                return Reply.Fail("This proposal already ran or expired. Its report was retired. Check with the host before new work.");
            if (Net.IsServer && request.Action=="apply_edit" && e?.Preview!=null)
            {
                if (Time.unscaledTime>=e.Expiry || !Active(e) || Authority.DeniedForShip(e.Endpoint.Ship)!=null)
                {
                    Withdraw(e);
                    return Reply.Fail("Guest or ship changed. Request another proposal.");
                }
                if (request.ShipId!=e.ShipId || request.PreviewId!=e.Preview || !request.ConfirmSession)
                    return Reply.Fail("Confirm this exact guest proposal as the host.");
                var applied=live.Execute(request);
                if (applied.Ok && applied.Receipt?.Status=="pending")
                {
                    e.Accepted=true;
                    e.Preview=null;
                    e.Expiry=Math.Min(e.HardStop,Time.unscaledTime+120f);
                }
                return applied;
            }
            if (Net.IsClient && e!=null && request.Action=="verify_edit")
            {
                if (request.Offset<0) return Reply.Fail("Use a nonnegative offset.");
                if (e.Answer?.Receipt?.Status=="unknown" && Current(e.Endpoint,e.Peer) &&
                    Time.unscaledTime>=e.Next && e.Nonce!=Guid.Empty)
                    RequestStatus(e,Time.unscaledTime);
                return CurrentView(e,request);
            }
            if (request.RequestHost)
            {
                if (!Net.IsClient || request.Action!="preview_edit")
                    return Reply.Fail("Only a multiplayer guest can request host review with preview_edit.");
                return Offer(request,e);
            }
            if (Net.IsClient && e!=null)
                return Reply.Fail("This is a host proposal. Use verify_edit for its status. Only the host may change it.");
            return null;
        }
        catch (Exception ex) { return Reply.Fail("Host proposal unavailable. "+ex.Message); }
    }

    internal void Describe(Reply reply)
    {
        if (Net.IsClient)
            reply.Message+=" Use preview_edit with requestHost=true to ask the host to review and execute a proposal.";
        if (Net.IsServer && reply.Offer!=null && exchanges.Values.Any(e=>e.Preview==reply.Offer.PreviewId))
            reply.Message+=" "+reply.Offer.Description;
    }

    private Reply Offer(Request r,Exchange? existing)
    {
        if (r.Protocol!=LiveEdits.Protocol || r.Remove!=null || r.Replace!=null || r.AdaptivePlan!=null ||
            r.Part!=null || r.Parts!=null || r.Operations==null || r.Operations.Length is <1 or >MaxSteps ||
            string.IsNullOrWhiteSpace(r.ShipId) || r.EditApproved || r.ConfirmSession || r.PreviewId!=null)
            return Reply.Fail("Use the live ship ID and 1–16 steps without approval flags for a host review.");
        string id=r.OperationId??Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(id) || id.Length>128 || id.Any(char.IsControl))
            return Reply.Fail("Use a stable operation ID of 1–128 characters.");
        var payload=Encode(new Plan { Operations=r.Operations, Requirements=r.Requirements, Budget=r.Budget });
        if (existing!=null)
            return existing.ShipId==r.ShipId && existing.Payload!.SequenceEqual(payload)
                ? CurrentView(existing,r) : Reply.Fail("Use a new operation ID for a changed proposal.");
        if (exchanges.Count>=32) return Reply.Fail("32 active host proposals. Wait for a pending report.");
        var endpoint=Bind(directory.Resolve(r.ShipId!));
        var host=Roster?.GetServer();
        if (endpoint==null || host==null || !Current(endpoint,host))
            return Reply.Fail("A connected host on the same team and a networked ship are required.");
        var exchange=new Exchange { Ticket=Guid.NewGuid(), Peer=host, Endpoint=endpoint, HardStop=Time.unscaledTime+600f,
            ShipId=r.ShipId!, OperationId=id, Payload=payload, Expiry=Time.unscaledTime+12f };
        exchanges.Add(exchange.Ticket,exchange,id);
        RequestStatus(exchange,Time.unscaledTime);
        return CurrentView(exchange,r);
    }

    private static Reply CurrentView(Exchange e,Request request) =>
        GuestReply(e,e.Answer?.Receipt??new EditReceipt { Status="pending" },request.Summary,request.Offset,request);

    private static Reply GuestReply(Exchange e,EditReceipt full,bool summary=false,int offset=0,Request? request=null)
    {
        var view=request?.Detail!=null?LiveEdits.GuestView(full,request):null;
        if (view!=null && !view.Ok) return view;
        var result=view?.Receipt??LiveEdits.GuestPage(full,summary,offset);
        result.OperationId=e.OperationId;
        result.ShipId=e.ShipId;
        result.Actor="host";
        result.OriginalId=null;
        return new Reply { Ok=result.Status is not ("unknown" or "skipped" or "cancelled"),
            Receipt=result, Display=view?.Display, NextOffset=view?.NextOffset, Protocol=LiveEdits.Protocol, Message=result.Status switch
            {
                "preview" => "Awaiting explicit host approval. Use verify_edit for updates.",
                "pending" => "Waiting for the matched host's response. Use verify_edit with this operation ID.",
                "skipped" => "No host preview confirmed. Check matching mods, shared team and host availability.",
                "unknown" => "Host outcome unknown. Check with the host before issuing more edits.",
                _ => "Host proposal status is "+result.Status+". Only the host controls execution and undo."
            }};
    }

    private static void RequestStatus(Exchange e,float now)
    {
        e.Next=now+1f;
        // Only a handshake or read-only poll is retried. The plan is sent exactly once.
        Send(e.Endpoint,e.Peer,e.Nonce==Guid.Empty?Hello:Poll,e.Ticket,e.Nonce);
    }

    private void ReceiveGuest(Incoming m,float now)
    {
        if (!exchanges.TryGetValue(m.Ticket,out var e) || e.Peer!=m.Peer || e.Endpoint!=m.Endpoint) return;
        if (m.Kind==Challenge && m.Nonce!=Guid.Empty && e.Nonce==Guid.Empty && now<e.Expiry && Active(e))
        {
            e.Nonce=m.Nonce;
            e.Expiry=now+15f;
            e.Next=now+1f;
            Send(e.Endpoint,e.Peer,Propose,e.Ticket,e.Nonce,e.Payload);
        }
        else if (m.Kind==Report && m.Nonce==e.Nonce && e.Nonce!=Guid.Empty)
        {
            if (e.Answer?.Receipt?.Status is not (null or "pending" or "preview" or "preparing" or "waiting_materials" or "unknown")) return;
            var receipt=Decode<EditReceipt>(m.Payload);
            if (receipt?.Steps==null || receipt.Steps.Length>MaxSteps) return;
            bool finished=receipt.Status is not ("pending" or "preview" or "preparing" or "waiting_materials");
            if (e.Answer?.Receipt?.Status=="unknown" && !finished) return;
            e.Answer=GuestReply(e,receipt);
            e.Expiry=now+15f;
            e.Next=now+1f;
            if (finished) exchanges.Retire(e.Ticket,LiveOptions.Current.HistoryLimit);
        }
    }
}
