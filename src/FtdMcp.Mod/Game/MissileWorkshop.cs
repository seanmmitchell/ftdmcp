using System.Globalization;
using BrilliantSkies.Ftd.Missiles;
using BrilliantSkies.Ftd.Missiles.Components;
using BrilliantSkies.Ftd.Missiles.Blueprints;
using BrilliantSkies.Ftd.Missiles.Ui;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    internal static IEnumerable<MissileComponent> Catalogue()
    {
        foreach (enumMissileComponentCategory category in Enum.GetValues(typeof(enumMissileComponentCategory)))
        {
            IList<MissileComponent> entries;
            try { entries=R_Missiles.GetComponentsForCategory(category); }
            catch (KeyNotFoundException) { continue; } // Some installs have empty categories.
            foreach (var c in entries) yield return c;
        }
    }

    internal static string Encode(MissileBlueprint bp) => string.Join(",",bp.Components.Select(c=>
    {
        var bag=c.parameters;
        string id=((int)c.componentType).ToString(CultureInfo.InvariantCulture);
        return bag.Count==0 ? id : id+"("+string.Join("|",Enumerable.Range(0,bag.Count)
            .Select(i=>bag[i].Value.ToString("R",CultureInfo.InvariantCulture)))+")";
    }));

    internal static string[] MissileWarnings(MissileBlueprint bp,bool validate)
    {
        var warnings=new List<string>();
        if (bp.Components.Count==0 || bp.Components.All(c=>c is MissileBody))
        {
            const string error="No functional sections. A body-only missile can report loaded.";
            if (validate) throw new ArgumentException(error);
            warnings.Add(error);
        }
        for (int i=0;i<bp.Components.Count;i++)
        {
            var c=bp.Components[i];
            if (!c.CanBePlaced(bp,i))
            {
                string error=$"Invalid position {i} for {c.Name}.";
                if (validate) throw new ArgumentException(error);
                warnings.Add(error);
            }
            string warning=c.GetWarning(bp);
            if (!string.IsNullOrWhiteSpace(warning)) warnings.Add($"{i} {c.Name} — {warning}");
        }
        if (bp.Thrust<=0 && bp.ThrustWater<=0) warnings.Add("No sustained thrust. Check intended bomb or mine use.");
        if (bp.FuelPerSec>0 && bp.Fuel<=0) warnings.Add("No fuel for the thruster.");
        return warnings.ToArray();
    }

    internal static MissileBlueprint PlanMissile(LaunchpadAbstract pad,string text)
    {
        var source=pad.MissileBlueprint;
        if (source==null || pad.HasMissingGantry || source.Components.Count==0 ||
            pad.BlueprintBuilder.ComponentCount!=source.Components.Count)
            throw new ArgumentException("Wait for a complete, connected gantry chain.");
        var parts=CombatRules.Recipe(text,source.Components.Count);
        var catalogue=Catalogue().ToList();
        var plan=source.Copy();
        for (int i=0;i<parts.Length;i++)
        {
            var part=parts[i];
            var matches=catalogue.Where(c=>((int)c.componentType).ToString()==part.type ||
                string.Equals(c.Name,part.type,StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.GetType().Name,part.type,StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length!=1) throw new ArgumentException($"Use an installed component ID from inspect_missiles for '{part.type}'.");
            var original=source.Components[i].parameters;
            if (original.ModuleType.Locked || Enumerable.Range(0,original.Count).Any(j=>original[j].Locked))
                throw new ArgumentException($"Component {i} is locked.");
            var component=R_Missiles.GetNewMissileComponent(matches[0].componentType,source.Size,new UIParameterBag(0));
            var bag=component.parameters;
            bag.SmokeColor.Us=original.SmokeColor.Us;
            bag.FlameColor.Us=original.FlameColor.Us;
            if (part.values.Length>bag.Count) throw new ArgumentException($"Too many settings at position {i}.");
            for (int j=0;j<part.values.Length;j++)
            {
                var parameter=bag[j];
                if (part.values[j]<parameter.Min || part.values[j]>parameter.Max || parameter.Locked)
                    throw new ArgumentException($"Section {i}, {parameter.Name} must be unlocked and within {parameter.Min}–{parameter.Max}.");
                component.SetParameterValue(j,part.values[j]);
            }
            plan.Components[i]=component;
        }
        MissileWarnings(plan,true);
        return plan;
    }

    private static Setting MissileSetting(LaunchpadAbstract pad,string recipe)
    {
        var next=PlanMissile(pad,recipe);
        var before=pad.MissileBlueprint.Copy();
        string old=Encode(before), desired=Encode(next);
        // Preserve launcher-level options. Only the ordered sections on this pad change.
        void Install(MissileBlueprint bp) => pad.BlueprintBuilder.ApplyBlueprint(bp,false);
        return new Setting { Apply=()=>Install(next),Restore=()=>Install(before),
            IsApplied=()=>Encode(pad.MissileBlueprint)==desired,IsRestored=()=>Encode(pad.MissileBlueprint)==old };
    }
}

internal sealed partial class VesselInspector
{
    private static string MissileScale(MissileSize s) => s==MissileSize.S ? "small" : s==MissileSize.M ?
        "medium" : s==MissileSize.L ? "large" : s==MissileSize.H ? "huge" : s.Diameter+"m";

    private static IEnumerable<LaunchpadAbstract> Pads(MissileControl controller)
    {
        var pads=controller.Node?.launchPads;
        if (pads==null) yield break;
        for (int i=0;i<pads.Count;i++) if (pads[i] is { IsAlive:true,IsDeleted:false } pad) yield return pad;
    }

    private static object Section(MissileComponent c) => new
    {
        Id=(int)c.componentType, c.Name, Type=c.GetType().Name, Category=c.Category.ToString(),
        Parameters=Enumerable.Range(0,c.parameters.Count).Select(i=>
        {
            var v=c.parameters[i];
            return new { v.Name,v.Value,v.Min,v.Max,v.Step,v.Locked };
        }).ToArray()
    };

    private static Reply Missiles(MainConstruct ship,AllConstruct grid,Request r)
    {
        Block? target=r.Cell==null ? null : Target(grid,r.Cell);
        if (target is not (null or MissileControl or LaunchpadAbstract)) return Reply.Fail("Target a missile controller or launchpad.");
        var controllers=ship.MainWeaponsRestricted.GetAllWeapons().OfType<MissileControl>().ToList();
        var all=controllers.Where(c=>target is not MissileControl || ReferenceEquals(c,target))
            .SelectMany(c=>Pads(c).Select(p=>(controller:c,pad:p))).Where(x=>target is not LaunchpadAbstract || ReferenceEquals(x.pad,target)).ToList();
        if (r.Plan=="catalog")
        {
            var size=all.FirstOrDefault().pad?.Size ?? MissileSize.M;
            var entries=NativeEditor.Catalogue().ToList();
            return Data("Use the ID and positional parameters from these installed defaults. Specify a pad to match its size.",
                new { Size=MissileScale(size), Total=entries.Count, Components=entries.Skip(r.Offset).Take(PageSize)
                    .Select(c=>Section(R_Missiles.GetNewMissileComponent(c.componentType,size,new UIParameterBag(0)))).ToArray() },
                Next(r.Offset,entries.Count));
        }
        if (r.Query!=null && target==null) return Reply.Fail("Target a single controller or pad for recipe changes.");
        int slots=r.Config!=null ? int.Parse(r.Config["slots"]) : r.Query?.Split(',').Length ?? 0;
        if (slots<0 || (r.Config!=null && slots==0)) return Reply.Fail("Use a positive slot count.");
        var matches=all.Where(x=>(slots==0 || x.pad.MissileBlueprint?.Components.Count==slots) &&
            (r.Name==null || string.Equals(MissileScale(x.pad.Size),r.Name,StringComparison.OrdinalIgnoreCase))).ToList();
        if (r.Query!=null && (matches.Count==0 || matches.Select(x=>x.pad.Size).Distinct().Count()>1))
            return Reply.Fail("No unique pad format matched. Check controller, slots and size before applying.");
        var suggestions=new List<EditOp>();
        object Describe(LaunchpadAbstract pad,MissileControl controller)
        {
            var bp=pad.MissileBlueprint;
            if (bp==null || bp.Components.Count==0)
            {
                if (r.Query!=null) throw new ArgumentException("The selected launcher has no settled gantry chain.");
                return new { Controller=Locator(controller), Pad=Locator(pad), Warning="No assembled missile." };
            }
            var proposed=r.Query==null ? null : NativeEditor.PlanMissile(pad,r.Query);
            bool changed=proposed!=null && NativeEditor.Encode(bp)!=NativeEditor.Encode(proposed);
            if (changed) suggestions.Add(Suggest(pad,new() { ["missileRecipe"]=r.Query! },r.Offset+suggestions.Count));
            return new
            {
                Controller=Locator(controller), ControllerName=controller.IdSet?.Name.Us, Pad=Locator(pad),
                Size=MissileScale(pad.Size),pad.HasMissingGantry,pad.Loaded,pad.NextReloadTime,pad.TubeCount,
                LoadedTubes=Enumerable.Range(0,pad.MissileTubes.Count).Count(pad.TubeLoaded),
                Iff=controller.Node.IFF.Count, ReadyReason=controller.ReadyReasonNow.ToString(),
                Slots=bp.Components.Count,Recipe=NativeEditor.Encode(bp),Sections=bp.Components.Select(Section).ToArray(),
                bp.MaterialCost,bp.ReloadTime,bp.LifeTime,bp.Fuel,bp.Thrust,
                Warnings=NativeEditor.MissileWarnings(bp,false),
                Proposed=proposed==null ? null : new { Changed=changed,Recipe=NativeEditor.Encode(proposed),
                    Warnings=NativeEditor.MissileWarnings(proposed,false),proposed.MaterialCost,proposed.ReloadTime }
            };
        }
        var page=matches.Skip(r.Offset).Take(PageSize).Select(x=>Describe(x.pad,x.controller)).ToArray();
        return Data("Only matching connected pads on this page are suggested. Review warnings and collect all pages before preview_edit.",
            new { Connected=all.Count,Matched=matches.Count,Pads=page },Next(r.Offset,matches.Count),suggestions.ToArray());
    }
}
