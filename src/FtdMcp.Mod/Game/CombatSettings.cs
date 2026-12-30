using System.Globalization;
using BrilliantSkies.Ai;
using BrilliantSkies.Ai.Modules;
using BrilliantSkies.Ai.Modules.Behaviour;
using BrilliantSkies.Ai.Modules.Manoeuvre;
using BrilliantSkies.Ai.Modules.Manoeuvre.Examples;
using BrilliantSkies.Ai.Modules.Manoeuvre.Examples.Ftd;
using BrilliantSkies.DataManagement.Vars;
using BrilliantSkies.Core.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    internal static Dictionary<string,string> CombatSettings(Block b,List<string>? locked,Dictionary<string,SettingMeta>? meta=null)
    {
        var result=new Dictionary<string,string>();
        void Read<T>(string key,Var<T> v)
        {
            result[key]=Convert.ToString(v.Us,CultureInfo.InvariantCulture) ?? "";
            if (meta!=null) meta[key]=SettingMeta.Read(v);
            if (v.Locked) locked?.Add(key);
        }
        if (b is AdvCannonFiringPiece gun && gun.Data is { } d)
        {
            Read("desiredGauge",d.DesiredGauge);
            Read("forceDesiredGauge",d.ForceDesiredGauge);
            Read("barrelCount",d.BarrelCount);
            Read("allowBarrelSpin",d.AllowBarrelSpin);
            Read("allowRailgunSpin",d.AllowRailgunSpin);
            Read("dontFireBelow",d.DontFireBelow);
            Read("untouchableReserve",d.UntouchableReserve);
            Read("invertSpinDirection",d.InvertSpinDirection);
            Read("disableBarrelReciprocation",d.DisableBarrelReciprocation);
            Read("barrelSpacing",d.BarrelSpacing);
            Read("maxFireRatePerMinute",d.MaxFireRatePerMinute);
            Read("idleAzimuth",d.IdleAzimuth);
            Read("idleElevation",d.IdleElevation);
            Read("aimingArc",d.AimingArcType);
            Read("energyToUse",d.EnergyToUse);
            Read("fractionForAccuracy",d.FractionForAccuracy);
            Read("allowSemiChargedRailFiring",d.AllowSemiChargedRailFiring);
        }
        if (b is AdvCannonAmmoIntake feeder && feeder.Info is { } info)
        {
            int level=info.ConnectionLevel.Us;
            result["shellIndex"]=level>=2 ? (level-2).ToString() : level<0 ? "none" : "external";
            if (level is 0 or 1) result["externalAddress"]=level+"/"+info.LocalPosition.Us;
            if (info.ConnectionLevel.Locked || info.LocalPosition.Locked) locked?.Add("shellIndex");
        }
        if (b is LaunchpadAbstract pad && pad.MissileBlueprint is { } bp)
        {
            result["missileRecipe"]=Encode(bp);
            if (bp.Components.Any(c=>c.parameters.ModuleType.Locked)) locked?.Add("missileRecipe");
        }
        if (b is AIMainframe ai && ai.Pack is { } p && p.Adjustments is { } a)
        {
            Read("movement",p.Movement);
            Read("firing",p.Firing);
            Read("manoeuvre",p.SelectedManoeuvreId);
            Read("behaviour",p.SelectedBehaviourId);
            Read("turningCircle",a.TurningCircle);
            Read("waterDepthRequired",a.WaterDepthRequired);
            Read("altReferenceType",a.AltReferenceType);
            Read("allowReverse",a.AllowReverse);
            Read("terrainPredictionTime",a.TerrainPredictionTime);
            Read("minAltitudeAboveLand",a.MinimumAltitudeAboveLand);
            Read("minAltitudeAboveWater",a.MinimumAltitudeAboveWater);
            Read("maxAltitude",a.MaximumAltitude);
            Read("collisionAvoidance",a.NewCollisionAvoidSettings);
            if (p.GetSelectedBehaviour(out var routine) && routine is BehaviourCircleAtDistance c)
            {
                Read("circleDistance",c.DistanceToMaintain);
                Read("preferredSide",c.PreferredSide);
                Read("minApproachAngle",c.MinApproachAngle);
                Read("maxRetreatAngle",c.MaxRetreatAngle);
            }
            if (p.GetSelectedManoeuvre(out var manoeuvre) && manoeuvre is ShipManoeuvre m)
            {
                Read("stopWithin",m.StopWithin);
                Read("slowdownDistance",m.SlowsOverTheLast);
                Read("restartDistance",m.SetsOffAgainAt);
                Read("idealPitch",m.IdealPitch);
                Read("allowHover",m.AllowHover);
            }
        }
        return result;
    }

    private static readonly HashSet<string> AiKeys=new()
    {
        "movement","firing","manoeuvre","behaviour","turningCircle","waterDepthRequired","altReferenceType",
        "allowReverse","terrainPredictionTime","minAltitudeAboveLand","minAltitudeAboveWater","maxAltitude",
        "collisionAvoidance","circleDistance","preferredSide","minApproachAngle","maxRetreatAngle",
        "stopWithin","slowdownDistance","restartDistance","idealPitch","allowHover"
    };

    private static void ConfigureAi(AIMainframe main,Dictionary<string,string> options,List<Setting> changes)
    {
        var p=main.Pack;
        var a=p.Adjustments;
        AiBaseAbstract? Select(string key,AiRoutineType kind,Var<uint> id)
        {
            var pool=p.PackagesNotBeingRemoved.Where(r=>r.RoutineType==kind).ToList();
            if (!options.TryGetValue(key,out var text)) return pool.FirstOrDefault(r=>r.UniqueId==id.Us);
            Func<AiBaseAbstract>? create = (key,text?.Trim().ToLowerInvariant()) switch
            {
                ("manoeuvre","ship")=>()=>new ShipManoeuvre(),
                ("manoeuvre","land")=>()=>new LandManoeuvre(),
                ("manoeuvre","airplane")=>()=>new ManoeuvreAirplane(),
                ("manoeuvre","hover")=>()=>new ManoeuvreHover(),
                ("manoeuvre","six_axis")=>()=>new ManoeuvreSixAxis(),
                ("behaviour","circle")=>()=>new BehaviourCircleAtDistance(),
                _=>null
            };
            bool Match(AiBaseAbstract r)=>string.Equals(r.GetType().Name,text,StringComparison.OrdinalIgnoreCase) ||
                r.UniqueId.ToString()==text || VehicleProfiles.MatchesRoutine(text,r.GetType().Name);
            var matches=pool.Where(Match).ToList();
            if (matches.Count>1) throw new ArgumentException("Select one routine by its numeric ID.");
            if (matches.Count==1)
            {
                changes.Add(Bind(id,matches[0].UniqueId));
                return matches[0];
            }
            var fresh=create?.Invoke() ?? throw new ArgumentException($"Choose an installed {key} ID, a supported manoeuvre (ship, land, airplane, hover, six_axis), or circle behaviour.");
            if (id.Locked || (kind==AiRoutineType.Behaviour && !p.RoutineAvailability.WouldFit(1)))
                throw new ArgumentException("AI selection is locked or the mainframe needs more routine capacity.");
            bool Installed()=>p.PackagesNotBeingRemoved.Any(r=>ReferenceEquals(fresh,r));
            // Adding a package changes the mainframe's routine list. Require a reviewed preview.
            changes.Add(new Setting
            {
                Reversible=false,
                Apply=()=>{ p.NewPackage(fresh); id.Us=fresh.UniqueId; },
                IsApplied=()=>Installed() && id.Us==fresh.UniqueId,
                Restore=()=>{}, IsRestored=()=>false
            });
            return fresh;
        }
        var ship=Select("manoeuvre",AiRoutineType.Manoeuvre,p.SelectedManoeuvreId) as ShipManoeuvre;
        var circle=Select("behaviour",AiRoutineType.Behaviour,p.SelectedBehaviourId) as BehaviourCircleAtDistance;
        foreach (var pair in options.Where(kv=>AiKeys.Contains(kv.Key) && kv.Key is not ("manoeuvre" or "behaviour")))
        {
            var s=pair.Value;
            changes.Add(pair.Key switch
            {
                "movement"=>Choice(p.Movement,s),
                "firing"=>Choice(p.Firing,s),
                "turningCircle"=>Number(a.TurningCircle,s),
                "waterDepthRequired"=>Number(a.WaterDepthRequired,s),
                "altReferenceType"=>Choice(a.AltReferenceType,s),
                "allowReverse"=>Bind(a.AllowReverse,bool.Parse(s)),
                "terrainPredictionTime"=>Number(a.TerrainPredictionTime,s),
                "minAltitudeAboveLand"=>Number(a.MinimumAltitudeAboveLand,s),
                "minAltitudeAboveWater"=>Number(a.MinimumAltitudeAboveWater,s),
                "maxAltitude"=>Number(a.MaximumAltitude,s),
                "collisionAvoidance"=>Choice(a.NewCollisionAvoidSettings,s),
                "circleDistance" when circle!=null=>Number(circle.DistanceToMaintain,s),
                "preferredSide" when circle!=null=>Choice(circle.PreferredSide,s),
                "minApproachAngle" when circle!=null=>Number(circle.MinApproachAngle,s),
                "maxRetreatAngle" when circle!=null=>Number(circle.MaxRetreatAngle,s),
                "stopWithin" when ship!=null=>Number(ship.StopWithin,s),
                "slowdownDistance" when ship!=null=>Number(ship.SlowsOverTheLast,s),
                "restartDistance" when ship!=null=>Number(ship.SetsOffAgainAt,s),
                "idealPitch" when ship!=null=>Number(ship.IdealPitch,s),
                "allowHover" when ship!=null=>Bind(ship.AllowHover,bool.Parse(s)),
                _=>throw new ArgumentException($"Select ship manoeuvre or circle behaviour before setting {pair.Key}.")
            });
        }
    }

    internal static string OwnerCell(Block b)
    {
        Block? owner=b switch
        {
            LaunchpadAbstract pad=>pad.Node?.GoverningBlock,
            AdvCannonAmmoIntake intake=>intake.Node?.GoverningBlock,
            _=>null
        };
        if (owner==null || !owner.IsAlive || owner.IsDeleted)
            throw new ArgumentException("No live controller or firing piece is connected.");
        var p=owner.LocalPosition;
        var g=(AllConstruct)owner.GetConstructableOrSubConstructable();
        return (g.IsMain ? "main" : g.PersistentSubConstructIndex.ToString())+$"/{p.x}/{p.y}/{p.z}";
    }

    internal static void ValidateConfig(Block block,Dictionary<string,string> settings) => Configure(block,settings);
}

internal sealed partial class VesselInspector
{
    private static Block Target(AllConstruct grid,int[] cell)
    {
        var v=VesselPlans.Cell(cell);
        var b=grid.AllBasicsRestricted.GetBlockViaLocalPosition(new Vector3i(v[0],v[1],v[2]));
        return b!=null && b.IsAlive && !b.IsDeleted ? b : throw new ArgumentException("No live block at that grid and cell.");
    }

    private static EditOp Suggest(Block b,Dictionary<string,string> settings,int index=0)
    {
        if (b is LaunchpadAbstract or AdvCannonAmmoIntake) settings["ownerCell"]=NativeEditor.OwnerCell(b);
        NativeEditor.ValidateConfig(b,settings);
        return new EditOp { Action="configure",Key="config-"+b.LocalPosition.x+"-"+b.LocalPosition.y+"-"+b.LocalPosition.z+"-"+index,Grid=GridId((AllConstruct)b.GetConstructableOrSubConstructable()),
            Cell=Point(b.LocalPosition),Block=b.item.ComponentId.Guid.ToString(),Settings=settings };
    }

    private static Reply Intelligence(MainConstruct ship,AllConstruct grid,Request r)
    {
        var frames=ship.iBlockTypeStorage.MainframeStore.CopyToList();
        var chosen=r.Cell==null ? null : Target(grid,r.Cell) as AIMainframe ??
            throw new ArgumentException("Select a mainframe cell.");
        if (r.Config!=null && chosen==null) return Reply.Fail("Target one mainframe by cell and grid.");
        object Report(AIMainframe m)
        {
            var p=m.Pack;
            var warnings=new List<string>();
            var locked=new List<string>();
            if (!p.GetSelectedManoeuvre(out var movement)) warnings.Add("No active manoeuvre.");
            if (!p.GetSelectedBehaviour(out var behaviour)) warnings.Add("No active behaviour.");
            var measured=(movement as ShipManoeuvre)?.CircleSeen;
            if (measured>p.Adjustments.TurningCircle.Us) warnings.Add("Observed turn exceeds configured turning circle.");
            if (m.AIMainframeTotalGPPNeeded>m.AIMainframeTotalGPP) warnings.Add("Insufficient detection processing.");
            if (p.Movement.Us==MovementType.Off) warnings.Add("Movement disabled.");
            if (p.Firing.Us==FiringType.Off) warnings.Add("Firing disabled.");
            return new { Block=Locator(m),Settings=NativeEditor.CombatSettings(m,locked),Locked=locked,
                ActiveManoeuvre=movement?.GetType().Name,ActiveBehaviour=behaviour?.GetType().Name,
                MeasuredTurn=measured, Pathfinding=p.Adjustments.DescribePathingHeightsAndDepths(),
                Routines=p.PackagesNotBeingRemoved.Select(x=>new { Id=x.UniqueId, Name=x.GetType().Name, Kind=x.RoutineType.ToString() }).ToArray(),
                Warnings=warnings };
        }
        var items=chosen==null ? frames.Skip(r.Offset).Take(PageSize).Select(Report).ToArray() : new[]{ Report(chosen) };
        return Data("Settings apply only to the targeted mainframe. Adding a new manoeuvre or behaviour requires a reviewed preview.",
            new { Mainframes=items, Links=Ai(ship,r.Offset) },Next(r.Offset,Math.Max(frames.Count,Math.Max(ship.iBlockTypeStorage.LocalWeaponControllerStore.Count,ship.iBlockTypeStorage.DetectionComponents.Count))),
            r.Config!=null ? new[]{ Suggest(chosen!,r.Config) } : null);
    }
}
