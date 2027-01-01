using Assets.Scripts;
using Assets.Scripts.Persistence;
using BrilliantSkies.Core.FilesAndFolders;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Ftd.Avatar;
using BrilliantSkies.Ftd.Avatar.Build;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

// Handles belong to one Designer instance. Neither file paths nor arbitrary runtime IDs come over MCP.
internal sealed partial class FleetDirectory
{
    private readonly Dictionary<MainConstruct,string> ids = new();
    private readonly Dictionary<string,MainConstruct> byId = new(StringComparer.Ordinal);
    private readonly Dictionary<MainConstruct,(int force, int team, uint network)> identities = new();
    private readonly Dictionary<string,(BlueprintFile file, string id, DateTime modified)> files = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<MainConstruct,(ShipTrial trial,float until)> trials = new();
    private float nextSample;
    // New ships from a preset or a live copy. Their name can match a design they did not come from.
    private readonly HashSet<MainConstruct> unsaved = new();

    public void Reset() { ids.Clear(); byId.Clear(); identities.Clear(); files.Clear(); trials.Clear(); briefs.Clear(); DrivePolicies.Clear(); unsaved.Clear(); nextSample = 0; }

    // Only recently inspected team ships are sampled. Never block an MCP call while waiting for motion.
    public void Sample()
    {
        if (trials.Count == 0 || Time.time < nextSample) return;
        float now = Time.time;
        nextSample = now + .25f;
        foreach (var c in trials.Keys.ToArray())
        {
            try
            {
                var watch = trials[c];
                if (now > watch.until || c == null || c.Destroyed || !GAME_STATE.HasTeam ||
                    c.Team != GAME_STATE.MyTeam || c.GetForce()?.IsInPlay != true)
                {
                    trials.Remove(c!);
                    continue;
                }
                watch.trial.Observe(now,c.AllBasicsRestricted.GetNumberAliveBlocks(),c.Roll,c.Pitch);
            }
            catch (Exception) { trials.Remove(c!); }
        }
    }

    private static uint NetworkId(MainConstruct ship) =>
        BrilliantSkies.Core.Net.IsConnected ? ship.NetworkIdentity?.IdentityId?.Identity ?? 0 : 0;

    // Recheck the live binding on every lookup, including between steps of the same edit.
    // Full fleet enumeration is only needed for discovery or a changed binding.
    private bool Current(MainConstruct ship)
    {
        if (ship==null || ship.Destroyed || !GAME_STATE.HasTeam || ship.Team!=GAME_STATE.MyTeam ||
            !identities.TryGetValue(ship,out var stamp)) return false;
        var force=ship.GetForce();
        return force!=null && force.IsInPlay && ReferenceEquals(force.C,ship) &&
            stamp==(force.Id.Id,ship.Team.Id,NetworkId(ship)) &&
            ReferenceEquals(ForceManager.Instance?.GetForceByID(force.Id),force);
    }

    private void Forget(MainConstruct ship)
    {
        if (ids.TryGetValue(ship,out var id))
        {
            byId.Remove(id);
            DrivePolicies.Remove(id);
            briefs.Remove(id);
            ids.Remove(ship);
        }
        identities.Remove(ship);
        trials.Remove(ship);
        unsaved.Remove(ship);
    }

    private void Refresh()
    {
        var live = new HashSet<MainConstruct>();
        var manager = ForceManager.Instance;
        if (manager != null && GAME_STATE.HasTeam)
        {
            foreach (var force in manager.forces)
            {
                var c = force?.C;
                if (c == null || c.Destroyed || !force!.IsInPlay || c.Team != GAME_STATE.MyTeam ||
                    !ReferenceEquals(c.GetForce(), force)) continue;
                live.Add(c);
                // A native object can remain reachable while its force, team or network binding changes.
                // A stale handle must not silently follow that change, even if the ship name is identical.
                var stamp = (force.Id.Id, c.Team.Id, NetworkId(c));
                if (!identities.TryGetValue(c, out var previous) || previous != stamp)
                {
                    Forget(c);
                    string id=Guid.NewGuid().ToString("N");
                    ids[c] = id;
                    byId[id] = c;
                    identities[c] = stamp;
                }
            }
        }
        foreach (var removed in ids.Keys.Where(c => !live.Contains(c)).ToArray())
            Forget(removed);
    }

    internal MainConstruct Resolve(string shipId)
    {
        var ship=Find(shipId);
        if (Current(ship)) return ship;
        Forget(ship);
        throw new ArgumentException("Ship binding changed. List ships again.");
    }

    internal string? IdFor(MainConstruct ship)
    {
        if (Current(ship) && ids.TryGetValue(ship,out var known)) return known;
        Refresh();
        return ids.TryGetValue(ship,out var id) ? id : null;
    }

    private MainConstruct Find(string? id) =>
        id!=null && byId.TryGetValue(id,out var ship) ? ship : throw new ArgumentException("Ship is no longer live. List ships again.");

    public Reply Submit(Shipyard yard, ShipDraft draft)
    {
        Refresh();
        var before = new HashSet<MainConstruct>(ids.Keys);
        var result = yard.Spawn(draft);
        if (!result.Ok) return result;
        try
        {
            Refresh();
            var spawnedShips = ids.Keys.Where(c => !before.Contains(c)).ToArray();
            foreach (var c in spawnedShips)
                if (!draft.Members.Any(m => m.FromFile && m.Design.Name == c.GetBlueprintName())) unsaved.Add(c);
            result.Ships = spawnedShips.Take(draft.Members.Count).Select(c => Read(c,null)).ToArray();
            foreach (var reading in result.Ships)
                if (byId.TryGetValue(reading.ShipId,out var spawned)) reading.Advice=VesselInspector.StartupReport(spawned);
        }
        catch (Exception)
        {
            // A host may acknowledge later. Never turn an accepted request into a retryable spawn.
            result.Message += " Ship readings are pending.";
        }
        return result;
    }

    private static string Label(string? s) => string.IsNullOrEmpty(s) ? "Unnamed" :
        new string(s.Where(c => !char.IsControl(c)).Take(70).ToArray());

    private ShipReading Read(MainConstruct c, MainConstruct? selected)
    {
        var data = c.AllBasicsRestricted;
        Vector3 min = data.GetMin(), max = data.GetMax();
        var p = c.PowerUsageCreationAndFuelRestricted;
        var material = c.GetForce()?.Material;
        var inventory = c.iBlockTypeStorage;
        return new ShipReading
        {
            ShipId = ids[c], Name = Label(c.GetBlueprintName()), Selected = ReferenceEquals(c,selected),
            Blocks = data.GetNumberAliveBlocks(),
            RollDegrees = Math.Round(c.Roll,2), PitchDegrees = Math.Round(c.Pitch,2),
            SpeedMps = Math.Round(c.Velocity.magnitude,2), MaxPower = p.MaxPower,
            Materials = material?.Quantity, Engines = inventory.FuelEngineStore.Count,
            Propulsion = inventory.PropulsionStore.Count,
            Min = new[] { (int)min.x,(int)min.y,(int)min.z },
            Max = new[] { (int)max.x,(int)max.y,(int)max.z },
            Status = $"{Vector3.Distance(Camera.main.transform.position,c.SafePosition):0} m away, " +
                $"roll {c.Roll:0.0}, pitch {c.Pitch:0.0}, speed {c.Velocity.magnitude:0.0} m/s, " +
                $"max power {p.MaxPower:0}, engines {inventory.FuelEngineStore.Count}, " +
                $"materials {material?.Quantity:0}/{material?.Maximum:0}, propulsion {inventory.PropulsionStore.Count}"
        };
    }

    // In build mode, the ship being built. Otherwise ask FtD for the ship in view or the closest one,
    // as its own save screen does.
    private CurrentShip? InFront(MainConstruct? building,MainConstruct? near)
    {
        var ship = building ?? near;
        if (ship == null || !ids.TryGetValue(ship,out var id)) return null;
        return new CurrentShip { ShipId = id, Name = Label(ship.GetBlueprintName()), Reason = building != null
            ? "In build mode" : $"In view or closest, {Vector3.Distance(Camera.main.transform.position,ship.SafePosition):0} m away" };
    }

    private static MainConstruct? Near()
    {
        try
        {
            return ClientInterface.GetInterface()?.Get_I_All_ConstructableSelector()?.Get_LookC_CloseC(FindingReference.Camera);
        }
        catch (Exception) { return null; } // A missing camera or selector must not hide the ship list.
    }

    public Reply Execute(Request r, MainConstruct? selected)
    {
        if (r.Action == "blueprints")
        {
            var page = ShipReading.Page(Library(),r.Offset,r.Name);
            if (page.Ok) page.Message = "Use FileId with preview_fleet to preview a copy of a saved blueprint.";
            return page;
        }
        Refresh();
        if (r.Action == "ships")
        {
            var page = ShipReading.Page(ids.Keys.Select(c => Read(c,selected)),r.Offset,r.Name);
            page.CurrentShip = InFront(selected,selected == null ? Near() : null);
            return page;
        }
        var ship = Find(r.ShipId);
        if (r.Action == "read_ship")
        {
            var reading = Read(ship,selected);
            var trial = trials.TryGetValue(ship,out var old) ? old.trial : new ShipTrial();
            trial.Observe(Time.time,reading.Blocks,ship.Roll,ship.Pitch);
            trials[ship] = (trial,Time.time+18f);
            reading.TrialSamples = trial.Count;
            reading.Advice = trial.Advice(reading)+" "+VesselInspector.StartupReport(ship);
            return ShipReading.Page(new[] { reading },0);
        }
        if (r.Action == "focus")
        {
            ForceManager.Instance.FocusOnForce(ship.GetForce());
            return Reply.Success("Focused " + Label(ship.GetBlueprintName()));
        }
        var build = cBuild.GetSingleton();
        if (build == null) return Reply.Fail("Build controls are unavailable.");
        if (r.Cell is { Length: 3 } pos)
        {
            if (!build.GoToCell(ship,new Vector3i(pos[0],pos[1],pos[2])))
                return Reply.Fail("Designer could not target the requested cell. Inspect the ship again.");
        }
        else if (build.buildMode != enumBuildMode.active || !ReferenceEquals(build.GetC(),ship))
            build.RemoteCallToStartBuildOnThisConstructable(ship);
        if (build.buildMode != enumBuildMode.active || !ReferenceEquals(build.GetC(),ship))
            return Reply.Fail("Build selection was not confirmed. Inspect before retrying.");
        return Reply.Success("Editing " + Label(ship.GetBlueprintName()) + ". Verify the marker before placement.");
    }

    private static IEnumerable<BlueprintFile> Walk(BaseFolder<BlueprintFile> folder, int depth)
    {
        foreach (var file in folder.GetFiles(false)) yield return file;
        if (depth > 0)
            foreach (var child in folder.GetFolders())
                foreach (var file in Walk(child,depth-1)) yield return file;
    }

    private static string Root => Path.GetFullPath(BrilliantSkies.Core.Constants.Get.ProfilePaths.ConstructsDir().ToString())
        .TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private static bool Allowed(string path, string root)
    {
        if (!path.StartsWith(root,StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(".blueprint",StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return false;
        for (var p = path; p != null && p.Length >= root.Length; p = Path.GetDirectoryName(p))
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    private IEnumerable<ShipReading> Library()
    {
        string root = Root;
        if (!Directory.Exists(root)) yield break;
        foreach (var file in Walk(GameFolders.GetPlayerBlueprintFolderOnly(),8))
        {
            var path = Path.GetFullPath(file.TempGetFilePath());
            if (!Allowed(path,root) || !file.Exists || file.Corrupt || file.MadeByReforged || file.GetAlternativeSourceId() != -1) continue;
            var stamp = File.GetLastWriteTimeUtc(path);
            if (!files.TryGetValue(path,out var old) || old.modified != stamp)
                files[path] = (file,Guid.NewGuid().ToString("N"),stamp);
            yield return new ShipReading { Name = Label(file.Name), FileId = files[path].id, Blocks = file.BlockCount };
        }
    }

    public ShipDraft Import(ShipOrder order)
    {
        Blueprint? bp;
        if (order.FileId != null)
        {
            var entry = files.FirstOrDefault(pair => pair.Value.id == order.FileId);
            if (entry.Key == null || !Allowed(entry.Key,Root) || File.GetLastWriteTimeUtc(entry.Key) != entry.Value.modified)
                throw new ArgumentException("Personal blueprint changed. List blueprints again.");
            bp = entry.Value.file.Load(true);
        }
        else
        {
            Refresh();
            var ship = Find(order.ShipId);
            if (!ship.CreatorDetails.IsMine) throw new ArgumentException("Only the local creator can duplicate a live ship.");
            bp = BlueprintConverter.Convert(ship,false);
            if (bp?.COL != null) bp.COL = (Color[])bp.COL.Clone();
        }
        if (bp == null || bp.IsSubConstructable() || bp.BLP == null || bp.BLP.Length == 0)
            throw new ArgumentException("Choose a complete personal vehicle with at least one block.");
        var size = bp.MaxCords - bp.MinCords + Vector3.one;
        if (size.x <= 0 || size.y <= 0 || size.z <= 0 || size.magnitude > 600)
            throw new ArgumentException("Vehicle bounds are outside the placement range.");
        bp.blueprintName = order.Name ?? Label(bp.blueprintName);
        return new ShipDraft(new FleetDesign { Name = bp.blueprintName, Length = Mathf.CeilToInt(size.z),
            Beam = Mathf.CeilToInt(size.x), Depth = Mathf.CeilToInt(size.y) }, bp, bp.CalculateTotalBlockCount())
            { FromFile = order.FileId != null && order.Name == null };
    }
}
