using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private readonly Dictionary<MainConstruct,(long stamp,float time)> networks=new();
    private static readonly Vector3i[] Faces={ new(1,0,0),new(-1,0,0),new(0,1,0),new(0,-1,0),new(0,0,1),new(0,0,-1) };

    private sealed class Part
    {
        public string Kind="";
        public Vector3i Origin,Forward;
        public Block? Original;
        public string? Proposed;
        public bool Is(string text)=>Kind.IndexOf(text,StringComparison.OrdinalIgnoreCase)>=0;
    }

    private Reply Connections(MainConstruct ship,Request request)
    {
        var operations=request.Operations ?? Array.Empty<EditOp>();
        if (operations.Length>256) return Reply.Fail("Check up to 256 steps per call.");
        var grids=new List<AllConstruct>{ship};
        grids.AddRange(ship.AllBasicsRestricted.AllSubconstructsBelowUs.Where(c=>c!=null && !c.Destroyed));
        var guns=new List<AdvCannonFiringPiece>();
        var banks=new List<MissileControl>();
        foreach (var weapon in ship.MainWeaponsRestricted.GetAllWeapons())
        {
            if (weapon is AdvCannonFiringPiece gun) guns.Add(gun);
            else if (weapon is MissileControl bank) banks.Add(bank);
        }
        if (request.Plan=="preview" && grids.Count==1 && guns.Count==0 && banks.Count==0 &&
            operations.All(o=>o.Block==null || Resolve(o.Block).Code?.ClassName?.Contains("AdvCannon")!=true))
            return Reply.Success("No installed networks to check.");
        int limit=request.Plan=="preview" ? 16000 : 200000;
        if (grids.Sum(g=>g.AllBasicsRestricted.AliveAndDead.Blocks.Count)>limit)
            return Reply.Fail("Geometry exceeds the scan budget of "+limit+" blocks. Use a separate check_weapons call or inspect_region.");
        var issues=new List<object>();
        int count=0;
        void Warn(AllConstruct g,Vector3i p,string message,string? step=null)
        {
            if (count++>=request.Offset && issues.Count<PageSize)
                issues.Add(new { Grid=GridId(g),Cell=Point(p),Message=message,Step=step });
        }
        var map=new Dictionary<AllConstruct,Dictionary<Vector3i,Part>>();
        int occupied=0;
        long stamp=17;
        void Mix(int n)=>stamp=unchecked(stamp*1000003+n);
        foreach (var g in grids)
        {
            var layer=map[g]=new Dictionary<Vector3i,Part>();
            foreach (var b in g.AllBasicsRestricted.AliveAndDead.Blocks)
            {
                if (b==null || !b.IsAlive || b.IsDeleted) continue;
                if ((occupied+=b.LocalPositionsCount)>limit*3) return Reply.Fail("Geometry cell budget exceeded.");
                var part=new Part { Original=b, Kind=b.GetType().Name, Origin=b.LocalPosition,Forward=b.LocalForward };
                for (int i=0;i<b.LocalPositionsCount;i++) layer[b.LocalPositions[i]]=part;
                Mix(b.GetHashCode());
                Mix(b.LocalPosition.GetHashCode());
                Mix(b.LocalRotation.GetHashCode());
                if (b is AdvCannonComponent c) Mix(c.LinkedUp ? 1 : 0);
                if (b is AdvCannonAmmoIntake intake) Mix(intake.Info?.ConnectionLevel.Us??-1);
                if (b is AdvCannonAmmoClip clip) Mix(clip.ShellContainer?.Rack?.GetHashCode()??0);
            }
        }
        foreach (var op in operations)
        {
            if (op.Action=="configure") continue;
            if (op.Action is not ("remove" or "place" or "rotate" or "replace") || op.Grid?.StartsWith("@")==true)
                return Reply.Fail("Geometry requires existing grids and explicit placement, removal or rotation steps.");
            var g=Grid(ship,op.Grid);
            var layer=map[g];
            int[] cell=VesselPlans.Cell(op.Cell);
            var p=new Vector3i(cell[0],cell[1],cell[2]);
            layer.TryGetValue(p,out var old);
            if (op.Action!="place")
            {
                if (old?.Original==null || old.Origin!=p) return Reply.Fail("An overlay step needs an existing block at its root.");
                foreach (var q in old.Original.LocalPositions.Take(old.Original.LocalPositionsCount)) layer.Remove(q);
                if (op.Action=="remove") continue;
            }
            var item=op.Action=="rotate" ? old!.Original!.item : Resolve(op.Block??"");
            int rot=NativeEditor.StoredRotation(item,NativeEditor.SemanticRotation(op,item,g,layer.ContainsKey));
            var forward=Quats.IndexToQuaternion(rot)*Vector3.forward;
            var part=new Part { Kind=item.Code.ClassName,Proposed=op.Key, Origin=p,
                Forward=new Vector3i(Mathf.RoundToInt(forward.x),Mathf.RoundToInt(forward.y),Mathf.RoundToInt(forward.z)) };
            foreach (var q in NativeEditor.Footprint(item,p,rot))
            {
                if (++occupied>limit*3) return Reply.Fail("Overlay cell budget exceeded.");
                if (layer.ContainsKey(q)) Warn(g,q,"Proposed footprint overlaps another block.",op.Key);
                layer[q]=part;
            }
        }

        int traverses=0;
        long work=0;
        foreach (var turret in grids.OfType<SubConstruct>().Where(t=>t.ActiveBlock is Turrets))
        {
            if (!map.TryGetValue(turret.Parent,out var parent)) continue;
            // Express parent cells in the base's unturned local axes. The current yaw is irrelevant.
            var inverse=Quaternion.Inverse(turret.SpawnedLocalRotation);
            var origin=turret.SpawnedLocalPosition;
            var layers=map[turret].Where(e=>!ReferenceEquals(e.Value.Original,turret.ActiveBlock))
                .GroupBy(e=>e.Key.y).ToDictionary(group=>group.Key,
                    group=>group.Select(e=>(cell:e.Key,ring:CombatRules.Ring(e.Key.x,e.Key.z))).ToArray());
            if ((work+=parent.Count)>2000000) return Reply.Fail("Too many parent cells for a full traverse scan.");
            foreach (var pair in parent)
            {
                if (pair.Key==origin) continue;
                var v=inverse*((Vector3)pair.Key-(Vector3)origin);
                if (!layers.TryGetValue(Mathf.RoundToInt(v.y),out var row)) continue;
                var ring=CombatRules.Ring(v.x,v.z);
                if ((work+=row.Length)>8000000) return Reply.Fail("Sweep budget exceeded. Inspect smaller assemblies.");
                foreach (var e in row)
                {
                    if (!CombatRules.Overlap(ring,e.ring)) continue;
                    Warn(turret.Parent,pair.Key,$"Possible full-turn interference with turret {GridId(turret)} at [{e.cell.x},{e.cell.y},{e.cell.z}].",
                        pair.Value.Proposed??map[turret][e.cell].Proposed);
                    break;
                }
            }
            traverses++;
        }

        foreach (var g in grids)
        {
            var layer=map[g];
            foreach (var pair in layer)
            {
                var p=pair.Key;
                var part=pair.Value;
                if (p!=part.Origin) continue;
                var b=part.Original;
                if (b is AdvCannonComponent aps && !aps.LinkedUp) Warn(g,p,"Unlinked APS component. Check connection faces.");
                if (b is AdvCannonAmmoClip clip && clip.ShellContainer?.Rack==null) Warn(g,p,"Clip has no loader rack.");
                if (b is AdvCannonAmmoIntake feed && feed.Info?.Controller==null) Warn(g,p,"Feeder has no shell assignment.");
                if (b is MissileBlockComponent missile && !missile.LinkedUp) Warn(g,p,"Unlinked missile component.");
                if (b is LaunchpadAbstract pad)
                {
                    if (pad.HasMissingGantry) Warn(g,p,"Incomplete gantry.");
                    if (pad.MissileBlueprint?.Components.All(c=>c is BrilliantSkies.Ftd.Missiles.Components.MissileBody)==true)
                        Warn(g,p,"Body-only missile.");
                    var nose=pad.NosePosition+(Vector3)pad.LocalForward*.5f;
                    var v=new Vector3i(Mathf.RoundToInt(nose.x),Mathf.RoundToInt(nose.y),Mathf.RoundToInt(nose.z));
                    for (int i=0;i<12;i++,v+=pad.LocalForward)
                        if (layer.TryGetValue(v,out var obstacle))
                        {
                            Warn(g,v,"Possible obstruction in the first 12 m of a missile exit.",obstacle.Proposed);
                            break;
                        }
                }
                if (operations.Length==0) continue;
                if (part.Is("AmmoClip"))
                {
                    bool adjacent=false;
                    foreach (var dir in Faces)
                        if (layer.TryGetValue(p+dir,out var loader) && loader.Is("Autoloader"))
                        {
                            adjacent=true;
                            if (part.Forward!=loader.Forward)
                                Warn(g,p,"Clip and loader face different directions. Check feed alignment.",part.Proposed??loader.Proposed);
                        }
                    if (!adjacent && part.Proposed!=null) Warn(g,p,"No adjacent loader root. Check clip connection.",part.Proposed);
                }
                if (part.Is("AdvCannon5way") && layer.TryGetValue(p+part.Forward,out var neighbour) &&
                    neighbour.Is("AdvCannon") && (part.Proposed!=null || neighbour.Proposed!=null))
                    Warn(g,p,"Five-way cooler blocks the forward gauge path.",part.Proposed??neighbour.Proposed);
                if (part.Is("AmmoIntake") && part.Proposed!=null &&
                    (!layer.TryGetValue(p+part.Forward,out var dest) || !(dest.Is("Clip") || dest.Is("loader") || dest.Is("FiringPiece"))))
                    Warn(g,p,"Feeder does not face a clip, loader or firing piece.",part.Proposed);
            }
        }
        foreach (var gun in guns)
        {
            var g=(AllConstruct)gun.GetConstructableOrSubConstructable();
            Mix(gun.Node.intakes.Count);
            if (gun.Node.intakes.Count==0) Warn(g,gun.LocalPosition,"No connected intakes.");
            if (!gun.Node.HasEnoughGaugeIncreases) Warn(g,gun.LocalPosition,"Insufficient gauge path.");
            if (gun.BarrelSystem.Coolers==0) Warn(g,gun.LocalPosition,"No connected cooling blocks.");
            if (gun.Node.BarrelBlocks.Count==0) Warn(g,gun.LocalPosition,"No linked barrel blocks.");
        }
        foreach (var bank in banks)
        {
            int n=Pads(bank).Count();
            Mix(n);
            if (n==0) Warn((AllConstruct)bank.GetConstructableOrSubConstructable(),bank.LocalPosition,"No pads linked to controller.");
        }
        foreach (var controller in ship.iBlockTypeStorage.LocalWeaponControllerStore.CopyToList())
            if (!controller.LinkedUp || controller.Weapons==null || controller.Weapons.Count==0)
                Warn((AllConstruct)controller.GetConstructableOrSubConstructable(),controller.LocalPosition,"Controller lacks an AI or weapon link.");
        if (networks.Count>=32 && !networks.ContainsKey(ship)) networks.Clear();
        bool stable=networks.TryGetValue(ship,out var last) && last.stamp==stamp;
        if (!stable) networks[ship]=(stamp,Time.time);
        stable &= Time.time-last.time>=.5f;
        string message=request.Plan=="preview"
            ? $"Weapon forecast reports {count} finding(s). "+(stable?"Stable observations.":"Native links are provisional.")
            : "Conservative full-yaw cell sweep and face checks. Overlay predicts geometry only. Repeat after 0.5 game seconds for stable native links.";
        return Data(message,
            new { TurretsChecked=traverses,Guns=guns.Count,MissileControllers=banks.Count,ProposedSteps=operations.Length,
                NetworkStatus=stable ? "stable observations" : "provisional",TotalFindings=count,Findings=issues },Next(request.Offset,count));
    }
}
