using BrilliantSkies.Ftd.AdvancedCannons;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    private static Setting GunSetting(AdvCannonFiringPiece gun,string key,string s)
    {
        var d=gun.Data;
        return key switch
        {
            "desiredGauge"=>Number(d.DesiredGauge,s,.018f,.5f),
            "forceDesiredGauge"=>ForceGauge(gun,bool.Parse(s)),
            "barrelCount"=>Integer(d.BarrelCount,s,1,6),
            "allowBarrelSpin"=>Bind(d.AllowBarrelSpin,bool.Parse(s)),
            "allowRailgunSpin"=>Bind(d.AllowRailgunSpin,bool.Parse(s)),
            "dontFireBelow"=>Number(d.DontFireBelow,s,0,1),
            "untouchableReserve"=>Number(d.UntouchableReserve,s,0,1),
            "invertSpinDirection"=>Bind(d.InvertSpinDirection,bool.Parse(s)),
            "disableBarrelReciprocation"=>Bind(d.DisableBarrelReciprocation,bool.Parse(s)),
            "barrelSpacing"=>Number(d.BarrelSpacing,s),
            "maxFireRatePerMinute"=>Number(d.MaxFireRatePerMinute,s,1,2400),
            "idleAzimuth"=>Number(d.IdleAzimuth,s,-179,179),
            "idleElevation"=>Number(d.IdleElevation,s,-90,90),
            "aimingArc"=>Choice(d.AimingArcType,s),
            "energyToUse"=>Number(d.EnergyToUse,s,1.01f,200000),
            "fractionForAccuracy"=>Number(d.FractionForAccuracy,s,0,1),
            "allowSemiChargedRailFiring"=>Bind(d.AllowSemiChargedRailFiring,bool.Parse(s)),
            _=>throw new ArgumentException("Unknown gun setting. Use inspect_aps for supported keys and feeder assignments.")
        };
    }

    private static Setting ForceGauge(AdvCannonFiringPiece gun,bool value)
    {
        var setting=Bind(gun.Data.ForceDesiredGauge,value);
        bool previous=gun.Data.ForceDesiredGauge.Us;
        setting.Apply=()=>gun.SetForcedDesiredGauge(value);
        setting.Restore=()=>gun.SetForcedDesiredGauge(previous);
        return setting;
    }

    internal static IEnumerable<ConstructApsShellManager> Rounds(MainConstruct main)
    {
        var shells=main.ApsShellsRestricted;
        for (int i=0;i<shells.ShellCount;i++) yield return shells.GetShellByArrayIndex(i);
    }

    private static Setting AssignShell(AdvCannonAmmoIntake intake,string text)
    {
        var info=intake.Info;
        if (!intake.LinkedUp || info.LocalPosition.Locked || info.ConnectionLevel.Locked)
            throw new ArgumentException("Intake is unlinked or locked.");
        var main=((AllConstruct)intake.GetConstructableOrSubConstructable()).Main;
        var previous=info.Controller;
        var desired=text=="none" ? null : Rounds(main).SingleOrDefault(c=>c.Index.ToString()==text && c.HasModel)
            ?? throw new ArgumentException("Choose a valid shellIndex from inspect_aps or none.");
        if (previous==null && info.ConnectionLevel.Us!=-1)
            throw new ArgumentException("Unresolved prior connection. Wait for the ammo network.");
        return new Setting { Apply=()=>info.Controller=desired!,Restore=()=>info.Controller=previous!,
            IsApplied=()=>ReferenceEquals(info.Controller,desired),IsRestored=()=>ReferenceEquals(info.Controller,previous) };
    }

    private static Setting DesignShell(AdvCannonFiringPiece gun,Dictionary<string,string> options)
    {
        if (!options.TryGetValue("newShellName",out var name) || !options.TryGetValue("shellModules",out var recipe) ||
            options.Count!=2 || name.Length>24 || name.Length==0 || name.Trim()!=name || name.Any(char.IsControl))
            throw new ArgumentException("Use newShellName (1–24 characters) and shellModules together in a separate step.");
        var main=((AllConstruct)gun.GetConstructableOrSubConstructable()).Main;
        var shells=main.ApsShellsRestricted;
        if (shells.ShellCount>=shells.MaxShellCount || Rounds(main).Any(c=>string.Equals(c.ShellName,name,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Shell library full or name in use. Existing designs are protected.");
        var types=recipe.Split(',').AsEnumerable().Reverse().Select(s=>
            Enum.TryParse<ShellModuleType>(s.Trim(),true,out var part) && Enum.IsDefined(typeof(ShellModuleType),part) ?
                part : throw new ArgumentException($"Unknown shell module {s}.")).ToArray();
        if (types.Length is <1 or >20) throw new ArgumentException("Use 1–20 modules from nose to base.");
        var draft=ShellDesignDraft.Of(types);
        if (draft.Modules.Count!=types.Length || !draft.IsValid || draft.Modules.Any(x=>x.IsDeprecated))
            throw new ArgumentException("Invalid shell layout. Check head, body, rear and casing order.");
        ConstructApsShellManager? created=null;
        return new Setting
        {
            Reversible=false,
            Apply=()=>
            {
                created=shells.AddShell();
                if (created==null) throw new InvalidOperationException("FtD refused the new shell.");
                try
                {
                    if (created.ShellNameInput.Locked || created.PartCountInput.Locked)
                        throw new InvalidOperationException("FtD locked shell editing.");
                    created.ShellNameInput.Us=name;
                    created.ApplyDesign(draft.Params);
                }
                catch { shells.RemoveShell(created); throw; }
            },
            IsApplied=()=>created!=null && Rounds(main).Contains(created) && created.HasModel &&
                created.ShellName==name && created.GetPartList().Select(x=>x.Type).SequenceEqual(types),
            Restore=()=>{}, IsRestored=()=>false
        };
    }
}

internal sealed partial class VesselInspector
{
    private static object Rack(IShellRackModel rack) => new
    {
        rack.IsFiringPiece,rack.ShellCount,rack.ShellCapacity,rack.LengthCapacity,rack.ReadyToLoad,
        Feeders=rack.Intakes.Select(Locator).ToArray(),
        Clips=rack.Containers.Select(x=>new { Block=Locator(x.AmmoClip),x.ShellCount,x.MaximumShellCount,
            LoaderFace=Point(x.OrientationToAutoloader) }).ToArray()
    };

    private static IEnumerable<IShellRackModel> Racks(AdvCannonFiringPiece gun)
    {
        var racks=gun.Node?.ShellRacks?.Racks;
        if (racks!=null) for (int i=0;i<racks.Count;i++) yield return racks[i];
    }

    private static double? Rpm(double count,double seconds) =>
        seconds>0 && !double.IsInfinity(seconds) ? Round(60*count/seconds) : null;

    private static object? Limits(AdvCannonFiringPiece gun,IAmmoController? controller)
    {
        if (controller==null || !controller.HasModel || gun.APSShellDiameter<=0 ||
            gun.BarrelSystem is not CannonMultiBarrelSystem barrel) return null;
        var shell=controller.GetShellAtDiameter(gun.APSShellDiameter);
        if (shell==null) return null;
        var prop=shell.Propellant;
        var loaders=Racks(gun).Where(r=>!r.IsFiringPiece).ToList();
        double? cooling=Rpm(barrel.BarrelCount,barrel.CooldownFactor*prop.CooldownTime);
        double feeds=gun.Node.intakes.Where(i=>ReferenceEquals(i.Info.Controller,controller) && i.LoadingTimeFactor>0)
            .Sum(i=>1d/i.LoadingTimeFactor);
        var recoil=prop.GetRecoil(Math.Min(prop.MaxRailDraw,gun.Data.EnergyToUse.Us)*(1-gun.Data.FractionForAccuracy.Us));
        return new { controller.ShellName,prop.TotalLength,prop.MuzzleVelocity,prop.IntakeTime,prop.CooldownTime,
            CoolingRpm=cooling,IntakeRpm=Rpm(feeds,prop.IntakeTime), LoaderRpm=Round(loaders.Sum(r=>r.MaxRpm(shell,false))), FedLoaderRpm=Round(loaders.Sum(r=>r.MaxRpm(shell,true))),
            EstimatedRecoilRecoveryRpm=Rpm(gun.Node.HydraulicRefresh,recoil),RecoilPerShot=recoil,
            NativeRpm=Round(gun.RateOfFire(shell,true)), CoolingLimited=cooling<gun.Data.MaxFireRatePerMinute.Us,
            ShortRacks=loaders.Count(r=>r.LengthCapacity+.001f<prop.TotalLength) };
    }

    private static object PlanCooling(AdvCannonFiringPiece gun,AllConstruct grid,int target,List<EditOp> changes)
    {
        if (target is <1 or >2400 || gun.BarrelSystem is not CannonMultiBarrelSystem barrel || barrel.BarrelCount<1)
            throw new ArgumentException("Set up the barrel first and choose 1–2400 RPM.");
        var model=gun.Node.intakes.Select(i=>i.Info?.Controller).Where(c=>c!=null && c.HasModel)
            .Distinct().Select(c=>c!.GetShellAtDiameter(gun.APSShellDiameter)).Where(s=>s!=null)
            .OrderByDescending(s=>s.Propellant.CooldownTime).FirstOrDefault();
        if (model==null) throw new ArgumentException("Assign a valid shell to an intake before sizing cooling.");
        double penalty=barrel.MultiBarrelCoolingPenalty();
        double multiplier=barrel.VentCoolingMultiplier();
        double gain=AdvCannonConstants.CoolerMultiplierIncrease*barrel.BarrelDiameterCoolerModifier()*
            penalty*barrel.BarrelCountCoolerFactor()/barrel.BarrelCount;
        double seconds=model.Propellant.CooldownTime*penalty;
        int required=CombatRules.CoolersNeeded(target,barrel.BarrelCount,seconds,multiplier,gain);
        var item=Index.Entries.FirstOrDefault(i=>i.Code?.ClassName?.EndsWith("AdvCannonVenting",StringComparison.Ordinal)==true &&
            i.SizeInfo.ArrayPositionsUsed==1);
        var occupied=new HashSet<Vector3i>();
        if (required>0 && item!=null)
        {
            foreach (var part in grid.AllBasicsRestricted.AliveAndDead.Blocks.OfType<AdvCannonComponent>()
                .Where(p=>p.IsAlive && p.LinkedUp && ReferenceEquals(p.Node,gun.Node) && p is AdvCannonVenting or AdvCannonGaugeIncrease))
            {
                if (changes.Count>=Math.Min(24,required)) break;
                foreach (var dir in Faces)
                {
                    if (changes.Count>=Math.Min(24,required)) break;
                    bool open=part is AdvCannon5way ? dir!=part.LocalForward :
                        part is AdvCannon4way ? dir!=part.LocalForward && dir!=part.LocalUp :
                        dir==part.LocalForward || dir== -part.LocalForward;
                    if (!open) continue;
                    var at=part.LocalPosition+dir;
                    if (grid.AllBasicsRestricted.GetBlockViaLocalPosition(at)!=null ||
                        grid.AllBasicsRestricted.GetSubConstructableViaLocalPosition(at)!=null || !occupied.Add(at)) continue;
                    var rot=Enumerable.Range(0,24).FirstOrDefault(i=>
                        UnityEngine.Vector3.Dot(Quats.IndexToQuaternion(i)*UnityEngine.Vector3.forward,(UnityEngine.Vector3)dir)>.99f);
                    changes.Add(VesselPlans.Place("cooler"+changes.Count,item.ComponentId.Guid,Point(at),rot,null,GridId(grid)));
                }
            }
        }
        return new { TargetRpm=target,AdditionalCoolersEstimated=required, Proposed=changes.Count,
            Remaining=Math.Max(0,required-changes.Count),Cooler=item?.ComponentId.Guid,
            Basis="Slowest assigned shell at current gauge and barrel count. Candidates need native placement and clearance review." };
    }

    private static Reply Aps(MainConstruct ship,AllConstruct grid,Request r)
    {
        var selected=r.Cell==null ? null : Target(grid,r.Cell) as AdvCannonFiringPiece ??
            throw new ArgumentException("Target a firing piece by its own grid and cell.");
        var guns=selected!=null ? new[]{selected} : ship.MainWeaponsRestricted.GetAllWeapons().OfType<AdvCannonFiringPiece>().ToArray();
        var shells=NativeEditor.Rounds(ship).ToList();
        var changes=new List<EditOp>();
        object? cooling=null;
        if (r.TargetCoolingRpm is int target)
        {
            if (selected==null || r.Config!=null) return Reply.Fail("Choose a firing piece and plan cooling separately after setting the gun and ammunition.");
            cooling=PlanCooling(selected,grid,target,changes);
        }
        if (r.Config!=null)
        {
            if (selected==null) return Reply.Fail("Select one firing piece for changes.");
            var config=new Dictionary<string,string>(r.Config);
            if (config.TryGetValue("shellIndex",out var index))
            {
                if (config.ContainsKey("shellModules")) return Reply.Fail("Create and verify the shell before assigning it.");
                config.Remove("shellIndex");
                if (selected.Node.intakes.Count==0) return Reply.Fail("No linked intakes.");
                foreach (var feeder in selected.Node.intakes)
                    if (NativeEditor.CombatSettings(feeder,null)["shellIndex"]!=index)
                        changes.Add(Suggest(feeder,new() { ["shellIndex"]=index },changes.Count));
            }
            var before=Settings(selected,new List<string>());
            foreach (var kv in config.ToArray())
                if (before.TryGetValue(kv.Key,out var old) && old==kv.Value) config.Remove(kv.Key);
            if (config.Count>0) changes.Insert(0,Suggest(selected,config,changes.Count));
            if (changes.Count>256) return Reply.Fail("Use separate feeder batches of at most 256.");
        }
        var max=Math.Max(guns.Length,shells.Count);
        object Gun(AdvCannonFiringPiece g)
        {
            var locked=new List<string>();
            var node=g.Node;
            var feeds=node.intakes;
            var racks=Racks(g).ToArray();
            var parts=((AllConstruct)g.GetConstructableOrSubConstructable()).AllBasicsRestricted.AliveAndDead.Blocks
                .OfType<AdvCannonComponent>().Where(x=>x.IsAlive && ReferenceEquals(x.Node,node) &&
                    x is AdvCannonVenting or AdvCannonGaugeIncrease or AdvCannonBarrel).ToList();
            int offset=selected==null ? 0 : r.Offset;
            int take=selected==null ? 0 : PageSize;
            if (selected!=null) max=new[]{max,racks.Length,feeds.Count,parts.Count}.Max();
            return new { Block=Locator(g),Settings=NativeEditor.CombatSettings(g,locked),Locked=locked,
                EffectiveGaugeMm=Round(g.APSShellDiameter*1000),node.HasEnoughGaugeIncreases,node.nGaugeIncreases,
                g.APSLoaded,g.APSBarrelLoaded,g.APSInaccuracy, MuzzleSpeed=g.GetSpeed(),
                g.BarrelSystem.BarrelLength,g.BarrelSystem.BarrelCount,g.BarrelSystem.Coolers,
                PhysicalBarrelBlocks=node.BarrelBlocks.Count, node.HydraulicCapacity,node.HydraulicRefresh,
                ReadyRounds=node.ShellRacks.ShellCount, Capacity=node.ShellRacks.ShellCapacity(),
                IntakeCount=feeds.Count,Unassigned=feeds.Count(f=>f.Info.Controller==null),
                LoaderCount=racks.Count(x=>!x.IsFiringPiece),ClipCount=racks.Sum(x=>x.Containers.Count),
                Limits=feeds.Select(f=>f.Info.Controller).Where(x=>x!=null).Distinct().Take(8).Select(x=>Limits(g,x)).ToArray(),
                Hardware=parts.Skip(offset).Take(take).Select(p=>new { Block=Locator(p), Forward=Point(p.LocalForward) }).ToArray(),
                Intakes=feeds.Skip(offset).Take(take).Select(f=>new { Block=Locator(f),Settings=NativeEditor.CombatSettings(f,null),
                    f.LinkedUp,Shell=f.Info.Controller?.ShellName }).ToArray(),
                Racks=racks.Skip(offset).Take(take).Select(Rack).ToArray() };
        }
        var report=(selected==null ? guns.Skip(r.Offset).Take(PageSize) : guns.AsEnumerable()).Select(Gun).ToArray();
        return Data("Target one firing piece for hardware and feed pages. Gauge and spacing use metres. Rate estimates are per shell. Change cooling with physical cooler placements or rotations and check_weapons.",
            new { Guns=report, CoolingPlan=cooling, Shells=shells.Skip(r.Offset).Take(PageSize).Select(x=>new { x.Index,x.ShellName,x.HasModel,
                Modules=x.GetPartList().AsEnumerable().Reverse().Select(m=>m.Type.ToString()).ToArray() }).ToArray(),
                AvailableModules=Enum.GetNames(typeof(ShellModuleType)) },Next(r.Offset,max),changes.ToArray());
    }
}
