using BrilliantSkies.Core.Widgets;
using BrilliantSkies.PlayerProfiles;
using BrilliantSkies.Core.JsonPlus.Converters;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Ftd.Constructs.Modules.Main.Origins;
using BrilliantSkies.Ftd.Modes.Common.LoadSaveUis;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Ftd.Planets.Instances.Headers;
using BrilliantSkies.Modding;
using BrilliantSkies.Modding.Containers;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdMcp.Mod;

internal sealed class Shipyard : IDisposable
{
    private static readonly Guid Vehicle = new("e63040c9-0027-4fd3-be30-67fe3e950140");
    private sealed class Ghost(string memberId, Blueprint bp, Mesh mesh, Vector3 anchor, Vector3 origin, Berth berth)
    {
        public readonly string MemberId = memberId;
        public readonly Blueprint Blueprint = bp;
        public readonly Mesh Mesh = mesh;
        public readonly Vector3 Anchor = anchor;
        public readonly Vector3 Origin = origin;
        public readonly Berth Berth = berth;
    }

    private Material? surface;
    private Vector3 cameraOrigin, ahead, across;
    private Quaternion rotation;
    private readonly List<Ghost> ghosts = new();
    private readonly List<(Vector3 center, float radius, float until)> outgoing = new();
    private string? draftId;
    private InstanceSpecification? instance;

    // Never spawn a new vehicle in campaign, adventure, missions or custom battles.
    public bool UpdateContext()
    {
        var current = InstanceSpecification.i;
        var header = current?.Header;
        if (header == null || !(header.IsSinglePlayerDesigner || header.IsMultiplayerMap)
            || header.CommonSettings?.BlueprintSpawningOptions != BlueprintSpawningOptions.FullAlive
            || !GAME_STATE.HasTeam || Camera.main == null) current = null;
        if (ReferenceEquals(current, instance)) return false;
        instance = current;
        outgoing.Clear();
        Show(null);
        return true;
    }

    public bool Active => instance != null;

    private static Blueprint Generate(ShipDraft draft)
    {
        if (draft.Snapshot is Blueprint captured) return captured;
        var design = draft.Design;
        var blocks = draft.Blocks;
        var items = Configured.i.Get<ModificationComponentContainerItem>();
        var ids = blocks.Select(b => b.Item).Append(Vehicle).Distinct().ToDictionary(id => id,
            id => (items.Find(id) ?? throw new ArgumentException("Missing item " + id)).ComponentId.RuntimeId);
        int count = blocks.Count;
        var positions = blocks.Select(b => new Vector3(b.X, b.Y, b.Z - design.Length / 2)).ToArray();
        var bp = new Blueprint(ProfileManager.Instance.GetModule<MProgression_Ftd>().GetAuthorStamp())
        {
            ItemNumber = ids[Vehicle],
            blueprintName = design.Name,
            GameVersion = "4.4.5.0", LocalRotation = Quaternion.identity,
            BLP = positions, BlockIds = blocks.Select(b => ids[b.Item]).ToArray(),
            BLR = blocks.Select(b => b.Rotation).ToArray(),
            BCI = new int[count], BlockState = new DeadState[count],
            BlockData = Array.Empty<byte>(), BlockStringData = Array.Empty<string>(),
            BlockStringDataIds = Array.Empty<int>(), COL = new Color[32],
            AliveCount = count, TotalBlockCount = count,
            MinCords = new Vector3(-design.Beam / 2, -design.Depth, blocks.Min(b => b.Z) - design.Length / 2),
            MaxCords = new Vector3(design.Beam / 2, blocks.Max(b => b.Y), (design.Length - 1) / 2)
        };
        // Request ordinary replenishment. FtD owns capacity and decides how much material is available.
        bp.CSI.MaterialProcurement0To100 = 100;
        return bp;
    }

    private static Mesh MakeMesh(ShipDraft draft, Blueprint bp)
    {
        var blocks = draft.Blocks;
        var items = Configured.i.Get<ModificationComponentContainerItem>();
        var positions = bp.BLP;
        // Bound temporary preview mesh allocations. Native spawn always receives the complete blueprint.
        int stride = draft.Snapshot == null ? 1 : Math.Max(1, (positions.Length + 49999) / 50000);
        int count = (positions.Length + stride - 1) / stride;
        int[] faces = [0,1,3,0,3,2, 4,6,7,4,7,5, 0,4,5,0,5,1, 2,3,7,2,7,6, 0,2,6,0,6,4, 1,5,7,1,7,3];
        var vertices = new Vector3[8 * count];
        var colors = new Color[8 * count];
        var indices = new int[faces.Length * count];
        for (int i = 0; i < count; i++)
        {
            int source = i * stride;
            bool imported = draft.Snapshot != null;
            bool slope = !imported && Fairing.IsSlope(blocks[i].Item);
            Quaternion turn = Quaternion.identity;
            if (slope)
            {
                var (f,u) = Fairing.Axes(blocks[i].Rotation);
                turn = Quaternion.LookRotation(new Vector3(f.X,f.Y,f.Z), new Vector3(u.X,u.Y,u.Z));
            }
            Vector3 pos = Vector3.zero, neg = Vector3.zero;
            if (imported)
            {
                var item = items.FindUsingTheRuntimeId(bp.BlockIds[source], out bool found);
                if (!found || item == null) throw new ArgumentException("A saved block is unavailable.");
                pos = item.SizeInfo.SizePos;
                neg = item.SizeInfo.SizeNeg;
                turn = Quats.IndexToQuaternion(bp.BLR[source]);
            }
            for (int j = 0; j < 8; j++)
            {
                if (imported)
                {
                    var extent = new Vector3((j&1) == 0 ? -.5f-neg.x : .5f+pos.x,
                        (j&2) == 0 ? -.5f-neg.y : .5f+pos.y, (j&4) == 0 ? -.5f-neg.z : .5f+pos.z);
                    vertices[i*8+j] = positions[source] + turn * (extent * .986f);
                    colors[i*8+j] = new Color(.25f,.92f,.84f,.68f);
                    continue;
                }
                var corner = new Vector3((j & 1) - .5f, (j >> 1 & 1) - .5f, (j >> 2 & 1) * blocks[i].Length - .5f);
                if (slope)
                {
                    if (j >= 4) corner.y = -.5f;
                    corner = turn * corner;
                }
                if (blocks[i].Item == Propulsion.Rudder && corner.y < 0) corner.y -= 1;
                vertices[i * 8 + j] = positions[i] + corner * .986f;
                colors[i * 8 + j] = blocks[i].Y > 0 ? new Color(.48f,.98f,1f,.78f) : new Color(.07f,.71f,.88f,.65f);
            }
            for (int j = 0; j < faces.Length; j++) indices[i * faces.Length + j] = i * 8 + faces[j];
        }
        return new Mesh { indexFormat = IndexFormat.UInt32, vertices = vertices, colors = colors, triangles = indices };
    }

    private List<Berth> Occupied()
    {
        var result = new List<Berth>();
        Berth Project(Vector3 center,float halfLength,float halfBeam)
        {
            var v = center - cameraOrigin;
            return new Berth(Vector3.Dot(v,across),Vector3.Dot(v,ahead),halfLength,halfBeam);
        }
        var manager = ForceManager.Instance ?? throw new ArgumentException("Designer fleet unavailable.");
        foreach (var force in manager.forces)
        {
            var c = force?.C;
            if (c == null || !force!.IsInPlay || c.Destroyed) continue;
            var bounds = c.AllBasicsRestricted;
            Vector3 lo = bounds.GetMin(), hi = bounds.GetMax();
            var span = (hi - lo + Vector3.one) * .5f;
            var t = c.myTransform;
            float Extent(Vector3 axis) => Mathf.Abs(Vector3.Dot(axis,t.forward))*span.z +
                Mathf.Abs(Vector3.Dot(axis,t.right))*span.x + Mathf.Abs(Vector3.Dot(axis,t.up))*span.y;
            result.Add(Project(c.SafeLocalToGlobal((hi+lo)*.5f),Extent(across),Extent(ahead)));
        }
        // Reserve positions while waiting for the host to materialize network spawn requests.
        outgoing.RemoveAll(r => r.until <= Time.unscaledTime);
        foreach (var r in outgoing) result.Add(Project(r.center,r.radius,r.radius));
        return result;
    }

    private void Clear()
    {
        foreach (var ghost in ghosts) UnityEngine.Object.Destroy(ghost.Mesh);
        ghosts.Clear();
        draftId = null;
    }

    public void Show(ShipDraft? draft)
    {
        if (draft == null) { Clear(); return; }
        if (!Active) throw new ArgumentException("Enter Designer to preview a new hull.");
        if (draftId == null)
        {
            var camera = Camera.main.transform;
            cameraOrigin = camera.position;
            ahead = Vector3.ProjectOnPlane(camera.forward, Vector3.up).normalized;
            if (ahead.sqrMagnitude < .5f) ahead = Vector3.forward;
            across = Vector3.Cross(Vector3.up, ahead);
            rotation = Quaternion.LookRotation(across, Vector3.up);
        }
        if (surface == null)
        {
            var shader = Shader.Find("Hidden/Internal-Colored") ?? throw new ArgumentException("Preview shader unavailable.");
            surface = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3000 };
            surface.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            surface.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            surface.SetInt("_Cull", (int)CullMode.Off);
            surface.SetInt("_ZWrite", 1);
        }

        var occupied = Occupied();
        var pending = new List<Ghost>();
        try
        {
            var near = Mathf.Max(42f,draft.Members.Max(m => m.Design.Length)*.86f);
            foreach (var member in draft.Members)
            {
                // An adjustment invalidates only its own geometry. Keep the other ships' meshes.
                var existing = ghosts.FirstOrDefault(g => g.MemberId == member.Id);
                var bp = existing?.Blueprint ?? Generate(member);
                var size = bp.MaxCords - bp.MinCords + Vector3.one;
                var berth = Berth.Find(occupied,near,size.z,size.x);
                occupied.Add(berth);
                near = berth.Ahead;
                var center = cameraOrigin + ahead * berth.Ahead;
                center.y = Mathf.Max(5f, member.Design.Depth * .7f);
                var origin = center - rotation * ((bp.MaxCords + bp.MinCords) * .5f);
                var anchor = origin + rotation * SpawnPivot.OriginBlockOrCentre(bp);
                pending.Add(new Ghost(member.Id,bp,existing?.Mesh ?? MakeMesh(member,bp),anchor,origin,berth));
            }
        }
        catch
        {
            foreach (var item in pending)
                if (!ghosts.Any(g => g.Mesh == item.Mesh)) UnityEngine.Object.Destroy(item.Mesh);
            throw;
        }
        foreach (var item in ghosts)
            if (!pending.Any(g => g.Mesh == item.Mesh)) UnityEngine.Object.Destroy(item.Mesh);
        ghosts.Clear();
        ghosts.AddRange(pending);
        draftId = draft.Id;
    }

    public void Draw()
    {
        if (surface == null) return;
        foreach (var g in ghosts)
            Graphics.DrawMesh(g.Mesh, Matrix4x4.TRS(g.Origin, rotation, Vector3.one), surface, 0);
    }

    public Reply Spawn(ShipDraft draft)
    {
        if (draftId != draft.Id || ghosts.Count != draft.Members.Count || !Active || !GAME_STATE.HasTeam ||
            instance?.Header?.CommonSettings?.BlueprintSpawningOptions != BlueprintSpawningOptions.FullAlive)
            return Reply.Fail("The placement preview has expired.");
        var occupied = Occupied();
        if (ghosts.Any(g => occupied.Any(g.Berth.Overlaps)))
            return Reply.Fail("Another ship entered the preview area. Cancel and preview again.");
        draftId = null;
        int sent = 0;
        try
        {
            foreach (var g in ghosts)
            {
                var where = PlanetList.MainFrame.FramePositionToUniversalPosition(g.Anchor);
                outgoing.Add((cameraOrigin + ahead * g.Berth.Ahead, Mathf.Max(g.Berth.HalfBeam,g.Berth.HalfLength),Time.unscaledTime+8));
                LoadingHelper.SpawnStandardBlueprint(g.Blueprint,where,rotation,GAME_STATE.MyTeam,false,false,true);
                sent++;
            }
            return Reply.Success("Sent " + string.Join(", ",ghosts.Select(g => g.Blueprint.blueprintName)) +
                " to Designer. List ships to verify arrival or press B on a hull to edit.");
        }
        catch (Exception)
        {
            var failure = Reply.Fail($"Submitted {sent} of {ghosts.Count} before an unknown result. Inspect ships before retrying.");
            failure.Consumed = true;
            return failure;
        }
    }

    public void Dispose()
    {
        Clear();
        if (surface != null) UnityEngine.Object.Destroy(surface);
    }
}
