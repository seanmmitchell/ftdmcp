using System.Runtime.CompilerServices;
using System.Runtime.Serialization.Json;
using BrilliantSkies.Core;
using NetInfrastructure;

namespace FtdMcp.Mod;

// Matched FtD 4.4.5 mods share the ship's own network identity. No reserved RPC
// numbers, player-provided addresses, separate listener or guest edit commands.
internal sealed partial class ProposalChannel
{
    private const int MaxBytes = 12 * 1024, MaxSteps = 16;
    private const int Hello = 1, Challenge = 2, Propose = 3, Poll = 4, Report = 5;
    // Older hosts would ignore the new orientation, color and source-identity fields.
    private const string Method = nameof(Endpoint.FtdMcp482d184bProposalV7);
    private static readonly byte[] Empty = { 0 };
    private static readonly ConditionalWeakTable<INetworkIdentity,Endpoint> Endpoints = new();
    private readonly Queue<Incoming> incoming = new();
    private int nextShip;

    private sealed class Incoming
    {
        public Endpoint Endpoint = null!;
        public IConnectionData Peer = null!;
        public int Kind;
        public Guid Ticket, Nonce;
        public byte[] Payload = null!;
    }

    private sealed class Endpoint(ProposalChannel owner, MainConstruct ship, INetworkIdentity identity)
    {
        // FtD exposes no unmonitor method. A registered handler must not retain a
        // previous world, editor queue or ship after leaving the lobby.
        public readonly WeakReference<ProposalChannel> Owner = new(owner);
        private readonly WeakReference<MainConstruct> target = new(ship);
        public MainConstruct Ship => target.TryGetTarget(out var current) ? current : null!;
        public readonly INetworkIdentity Identity = identity;
        public readonly uint Binding = identity.IdentityId.Identity;

        // MessageInfo is supplied by the game's receiver. No identity or role in
        // the guest payload is trusted. Defer every game lookup to the main thread.
        [NetworkMethod]
        public void FtdMcp482d184bProposalV7(int kind, Guid ticket, Guid nonce, byte[] payload, MessageInfo info)
        {
            if (!Owner.TryGetTarget(out var channel) || ticket == Guid.Empty || payload == null || payload.Length > MaxBytes ||
                info?.Sender == null || kind < Hello || kind > Report) return;
            lock (channel.incoming)
            {
                if (channel.incoming.Count >= 32) return;
                channel.incoming.Enqueue(new Incoming { Endpoint=this, Peer=info.Sender,
                    Kind=kind, Ticket=ticket, Nonce=nonce, Payload=payload });
            }
        }
    }

    private Endpoint? Bind(MainConstruct ship)
    {
        var id = ship.NetworkIdentity;
        if (id == null || !id.IsValid || id.IdentityId?.IsDefault != false) return null;
        if (Endpoints.TryGetValue(id,out var current))
        {
            if (!ReferenceEquals(current.Ship,ship) || id.IdentityId.Identity!=current.Binding) return null;
            current.Owner.SetTarget(this);
            return current;
        }
        if (id.GetMethod(Method,out _)) return null;
        var endpoint = new Endpoint(this,ship,id);
        id.MonitorThis(endpoint);
        if (!id.GetMethod(Method,out var call) || call.Method.DeclaringType != typeof(Endpoint)) return null;
        Endpoints.Add(id,endpoint);
        return endpoint;
    }

    // Discover a bounded set of team ships per frame. The client binds its requested ship directly.
    private void Discover()
    {
        var forces = ForceManager.Instance?.forces;
        if (forces == null || forces.Count == 0) return;
        for (int i=0; i<Math.Min(4,forces.Count); i++)
        {
            if (nextShip>=forces.Count) nextShip=0;
            var ship = forces[nextShip++]?.C;
            if (ship != null && !ship.Destroyed && ship.Team==GAME_STATE.MyTeam) Bind(ship);
        }
    }

    private static IConnectionDataCollection? Roster => NetSys.GetConnections<ClientData>()?.ConnectionData;

    private static bool Current(Endpoint endpoint, IConnectionData peer)
    {
        var ship = endpoint.Ship;
        if (!Net.IsConnected || !GAME_STATE.HasTeam || !peer.IsValid || !peer.IsStillAround || peer.IsMine ||
            ship == null || ship.Destroyed || ship.GetForce()?.IsInPlay != true ||
            ship.Team != GAME_STATE.MyTeam || peer.UntypedGameDecoration?.Team is not { } team || team!=ship.Team ||
            !endpoint.Identity.IsValid || endpoint.Identity.IdentityId?.Identity!=endpoint.Binding ||
            !ReferenceEquals(ship.NetworkIdentity,endpoint.Identity)) return false;
        var roster = Roster;
        return roster != null && ReferenceEquals(roster.GetById(peer.UniqueId),peer) &&
            (Net.IsServer || (Net.IsClient && ReferenceEquals(roster.GetServer(),peer)));
    }

    private static void Send(Endpoint endpoint,IConnectionData peer,int kind,Guid ticket,Guid nonce,byte[]? payload=null)
    {
        if (!Current(endpoint,peer)) return;
        var data = new object[] { kind,ticket,nonce,payload??Empty };
        if (Net.IsServer && kind is Challenge or Report)
            NetSys.System.SendMessageFromHostToOnePlayer(endpoint.Identity,Method,peer,data);
        if (Net.IsClient && kind is Hello or Propose or Poll)
            NetSys.System.SendMessageToHost(endpoint.Identity,Method,data);
    }

    private static byte[] Encode<T>(T value)
    {
        using var buffer = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(buffer,value);
        if (buffer.Length>MaxBytes) throw new ArgumentException("Split the proposal into smaller edits of up to 12 KiB.");
        return buffer.ToArray();
    }

    private static T Decode<T>(byte[] data)
    {
        using var stream = new MemoryStream(data,false);
        var settings = new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 2048 };
        return (T)new DataContractJsonSerializer(typeof(T),settings).ReadObject(stream)!;
    }
}
