using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private sealed class BaselineBlock
    {
        public Guid Id;
        public string Name="";
        public int[] Cell=Array.Empty<int>();
        public int Rotation,Color;
        public string Material="unknown";
        public bool Structural,CanRestore,Edited;
    }
    private sealed class Baseline
    {
        public string Token=Guid.NewGuid().ToString("N"),Ship="";
        public AllConstruct Grid=null!;
        public Dictionary<Vector3i,BaselineBlock> Entries=new();
    }
    private readonly Queue<Baseline> designs=new();
    private readonly Dictionary<string,(float time,double cost,int bots)> repairHistory=new();
    private static readonly Guid RepairBotId=new("bf0db0d2-8582-41d2-bcfe-5299bec3d06b");

    internal void NoteChange(string ship,EditOp op)
    {
        if (designs.Count==0 || op.Action is not ("remove" or "replace")) return;
        var grid=op.IsMainGrid()?"main":op.Grid;
        foreach (var d in designs.Where(d=>d.Ship==ship && d.Grid!=null && !d.Grid.Destroyed && GridId(d.Grid)==grid))
            if (d.Entries.TryGetValue(new Vector3i(op.Cell[0],op.Cell[1],op.Cell[2]),out var original)) original.Edited=true;
    }

    private static IEnumerable<Block> SurveyBlocks(MainConstruct ship,AllConstruct? focus=null)
    {
        var grids=focus!=null ? new[]{focus} : new[]{(AllConstruct)ship}.Concat(
            ship.AllBasicsRestricted.AllSubconstructsBelowUs.Where(c=>c!=null && !c.Destroyed).Cast<AllConstruct>()).ToArray();
        if (grids.Sum(g=>(long)g.AllBasicsRestricted.AliveAndDead.Blocks.Count)>200000)
            throw new ArgumentException("Survey limit is 200,000 blocks. Use a single grid or inspect_region.");
        foreach (var grid in grids)
            foreach (var b in grid.AllBasicsRestricted.AliveAndDead.Blocks)
                if (b!=null && !b.IsDeleted) yield return b;
    }

    private Reply CaptureDesign(MainConstruct ship,AllConstruct grid,Request r)
    {
        if (!r.ConfirmSnapshot) return Reply.Fail("Confirm the reference design with confirmSnapshot=true.");
        var d=new Baseline { Ship=r.ShipId!,Grid=grid };
        int unavailable=0;
        foreach (var b in SurveyBlocks(ship,grid))
        {
            if (!b.IsAlive) { unavailable++; continue; }
            if (d.Entries.Count>=32000) return Reply.Fail("Use a smaller grid. Design baselines support 32,000 anchors.");
            d.Entries[b.LocalPosition]=new BaselineBlock { Id=b.item.ComponentId.Guid,Cell=Point(b.LocalPosition),
                Rotation=Quats.QuaternionToIndex(b.LocalRotation),Color=b.color,Name=b.item.ComponentId.Name,
                Material=SelectionMaterial(b),Structural=b.item.ExtraSettings.StructuralComponent,
                CanRestore=NativeEditor.CanRestoreStructure(b) };
        }
        if (d.Entries.Count==0) return Reply.Fail("No intact blocks to capture.");
        designs.Enqueue(d);
        while (designs.Count>6) designs.Dequeue();
        return Data("Captured a session reference. Keep its SnapshotId. Only the last six captures are retained.",
            new { SnapshotId=d.Token,Grid=GridId(grid),Captured=d.Entries.Count,DestroyedExcluded=unavailable });
    }

    private static string SystemName(Block b)
    {
        if (b.item.ComponentId.Guid==RepairBotId) return "repair";
        if (b is Propeller or Rudder) return "propulsion";
        if (b is ConstructableWeapon or AdvCannonComponent) return "weapon";
        if (b is VehicleController or PIDGP) return "controls";
        string name=(b.item.ComponentId.Name+" "+b.item.Code?.ClassName).ToLowerInvariant();
        if (b is AIMainframe || name.Contains("radar") || name.Contains("wireless") || name.Contains("ai ")) return "AI";
        if (name.Contains("engine") || name.Contains("fuel") || name.Contains("battery")) return "power";
        return b.item.ExtraSettings.StructuralComponent ? "hull" : "other";
    }

    private Reply DamageReport(MainConstruct ship,AllConstruct grid,Request r)
    {
        bool restore=r.Action=="restore_design";
        if (restore && r.Plan=="capture") return CaptureDesign(ship,grid,r);
        if (restore && r.Plan!="plan") return Reply.Fail("Use capture or plan.");
        var baseline=designs.FirstOrDefault(b=>b.Token==r.SnapshotId && b.Ship==r.ShipId);
        if ((restore || r.SnapshotId!=null) && (baseline==null || baseline.Grid.Destroyed ||
            !ReferenceEquals(baseline.Grid,Grid(ship,GridId(baseline.Grid))) || r.Grid!=null && !ReferenceEquals(baseline.Grid,grid)))
            return Reply.Fail("Use an existing snapshotId for this exact live ship and grid.");
        var focus=baseline?.Grid??(r.Grid==null ? null : grid);
        var terms=Terms(r.Query);
        int bots=0,brokenBots=0,destroyed=0,damaged=0,scheduled=0,shown=0,repairable=0;
        double estimate=0;
        var systems=new Dictionary<string,int>();
        var page=new List<object>();
        bool compact=r.Detail is "summary" or "exceptions";
        bool selecting=r.Action=="inspect_damage" && (compact || r.Detail=="auto");
        var matches=new List<(Block? block,BaselineBlock? missing,Vector3i anchor,string? reason)>();
        bool InPage()
        {
            int i=shown++;
            if (selecting && shown>MaxMembers) throw TooLarge();
            return !compact && i>=r.Offset && i-r.Offset<PageSize;
        }
        foreach (var b in SurveyBlocks(ship,focus))
        {
            if (b.item.ComponentId.Guid==RepairBotId) { if (b.IsAlive) bots++; else brokenBots++; }
            if (b.IsAlive && b.CurrentHealth+.001f>=b.MaximumHealth) continue;
            if (b.IsAlive) damaged++; else destroyed++;
            bool assigned=b.GetScheduledForRepair()!=null;
            if (assigned) scheduled++;
            if (b.Repairable) repairable++;
            double fraction=b.IsAlive && b.MaximumHealth>0 ? Math.Max(0,1-b.CurrentHealth/b.MaximumHealth) : 1;
            double materials=Math.Max(0,b.item.Cost.Material)*fraction;
            estimate+=materials;
            string system=SystemName(b);
            systems.TryGetValue(system,out var count); systems[system]=count+1;
            if (restore || !Matches(b.item,terms)) continue;
            if (selecting) matches.Add((b,null,b.LocalPosition,null));
            if (!InPage()) continue;
            page.Add(new { Block=Locator(b),System=system,State=EngineeringPolicy.Condition(true,b.IsAlive,b.CurrentHealth,b.MaximumHealth,false),
                b.CurrentHealth,b.MaximumHealth,b.Repairable,Scheduled=assigned,MaterialEquivalent=Round(materials) });
        }
        var ops=new List<EditOp>();
        int edited=0,missing=0,replaced=0;
        if (baseline!=null)
        {
            foreach (var pair in baseline.Entries)
            {
                var saved=pair.Value;
                var current=baseline.Grid.AllBasicsRestricted.GetBlockViaLocalPosition(pair.Key);
                if (current!=null && !current.IsDeleted && current.item.ComponentId.Guid==saved.Id &&
                    current.LocalPosition==pair.Key && Quats.QuaternionToIndex(current.LocalRotation)==saved.Rotation) continue;
                string reason;
                if (saved.Edited) { reason="edited_out"; edited++; }
                else if (current!=null) { reason="occupied_or_changed"; replaced++; }
                else { reason="missing_unknown"; missing++; }
                if (terms.Any(t=>saved.Name.IndexOf(t,StringComparison.OrdinalIgnoreCase)<0 &&
                    saved.Id.ToString().IndexOf(t,StringComparison.OrdinalIgnoreCase)<0)) continue;
                if (selecting) matches.Add((null,saved,pair.Key,reason));
                if (!InPage()) continue;
                bool safe=reason=="missing_unknown" && saved.CanRestore;
                if (safe)
                {
                    var data=baseline.Grid.AllBasicsRestricted;
                    safe=NativeEditor.Footprint(Resolve(saved.Id.ToString()),pair.Key,saved.Rotation)
                        .All(p=>data.GetBlockViaLocalPosition(p)==null && data.GetSubConstructableViaLocalPosition(p)==null);
                }
                if (restore && safe) ops.Add(new EditOp { Key="restore-"+shown,Block=saved.Id.ToString(),
                    Grid=GridId(baseline.Grid),Cell=saved.Cell,Rotation=saved.Rotation,Color=saved.Color });
                page.Add(new { saved.Name,saved.Cell,saved.Rotation,State=reason,CanPropose=safe });
            }
        }
        var material=ship.GetForce()?.Material;
        double? accessible=Authority.MaterialsAt(ship,ship.SafePosition);
        double? rate=null;
        if (r.Action=="assess_repair")
        {
            if (repairHistory.TryGetValue(r.ShipId!,out var old) && Time.time-old.time>=1 && Time.time-old.time<120)
                rate=Round((old.cost-estimate)/(Time.time-old.time));
            if (repairHistory.Count>64) repairHistory.Clear();
            if (!repairHistory.ContainsKey(r.ShipId!) || Time.time-old.time>=1 || Time.time<old.time)
                repairHistory[r.ShipId!]=(Time.time,estimate,bots);
        }
        var result=Data(restore ? "Review unknown losses individually. Never replace native repair targets or confirmed edits. Preview candidates to check support." :
            "Repair assignments are native. Health-weighted material equivalent excludes contents and missing cells. Net recovery includes combat and edits.",
            new { Grid=focus==null?"all":GridId(focus),RepairBots=bots,DestroyedBots=brokenBots,Destroyed=destroyed,Damaged=damaged,
                Scheduled=scheduled,Repairable=repairable,DamageBySystem=systems,MaterialEquivalent=Round(estimate),
                FreeBuild=Authority.IsFreeBuild(ship),AccessibleMaterials=accessible,OnboardMaterials=material!=null && !double.IsInfinity(material.Quantity)?material.Quantity:(double?)null,
                NetRecoveryPerSecond=rate,EstimatedSecondsAtObservedRate=rate>0?Round(estimate/rate.Value):(double?)null,
                ConfirmedEdits=edited,MissingUnknown=missing,Changed=replaced,Links=Gaps(ship),Matching=shown,Entries=page },
            Next(r.Offset,shown),restore?ops.ToArray():null);
        if (selecting && (compact || shown>Math.Min(PageSize,LiveOptions.Current.PageSize) || OverLimit(result)))
        {
            if (r.Offset!=0) return Reply.Fail("Start at offset 0 to create a selection.");
            return Freeze(ship,r,focus==null?"all":GridId(focus),matches.Select(m=>m.block!=null?
                CaptureMember((AllConstruct)m.block.GetConstructableOrSubConstructable(),m.block,r.Brief):
                Missing(baseline!.Grid,m.anchor,m.reason!,m.missing)),r.SnapshotId,
                new { r.Query,Damaged=damaged,Destroyed=destroyed,Scheduled=scheduled,Repairable=repairable,
                    DamageBySystem=systems,MaterialEquivalent=Round(estimate),ConfirmedEdits=edited,
                    MissingUnknown=missing,Changed=replaced,Links=Gaps(ship) });
        }
        return InlinePage(result,r,shown,page.Count);
    }
}

internal sealed partial class NativeEditor
{
    internal static bool CanRestoreStructure(Block b) => SimpleStructural(b) && b.color>=0 && b.color<32 &&
        !b.LocalPositions.Take(b.LocalPositionsCount).Any(p=>((AllConstruct)b.GetConstructableOrSubConstructable())
            .DecorationsRestricted.GetDecorations(p,out var ds) && ds.Count!=0);
}
