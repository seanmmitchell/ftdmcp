using FtdMcp.Core;

public static class VesselChecks
{
    public static void Verify()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        static void Invalid(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new Exception("Unexpectedly accepted an invalid inspection.");
        }

        Require(VesselPlans.Volume(new[] {-8,0,0},new[] {7,15,31}) == 8192,"inclusive inspection bounds");
        Invalid(() => VesselPlans.Cell(null));
        Invalid(() => VesselPlans.Cell(new[] { int.MinValue,0,0 }));
        Invalid(() => VesselPlans.Volume(new[] {0,0,0},new[] {16,15,31}));
        Invalid(() => VesselPlans.Volume(new[] {2,0,0},new[] {1,0,0}));
        foreach (int length in new[] { 57,67 })
        {
            var draft = new ShipDraft("sleek-frigate",length);
            var map = draft.Blocks.SelectMany(b => b.Cells().Select(c => (c,b)))
                .ToDictionary(pair => (pair.c.Item1,pair.c.Item2,pair.c.Item3-length/2),pair => pair.b);
            var pads = draft.Design.Mounts.Select(m => m.Z - length/2).ToArray();
            var rubber=map.Where(x=>x.Value.Item==VesselPlans.Pad)
                .Select(x=>(x.Key.Item1,x.Key.Item2+1,x.Key.Item3));
            var sample=VesselPlans.PadCandidates(rubber,0).ToArray();
            Require(pads.All(z=>sample.Contains((0,1,z))),"both pads survive the full-hull rubber scan");
            Require(pads.SequenceEqual(length == 57 ? new[] {-14,13} : new[] {-16,15}),"frigate mount stations");
            foreach (int z in pads)
            {
                int[] p = {0,1,z};
                Require(map[(0,0,z)].Item == VesselPlans.Pad,"rubber pad center");
                for (int x=-1; x<=1; x++)
                for (int dz=-1; dz<=1; dz++)
                    Require(map.ContainsKey((x,0,z+dz)),"full gun support");
                Require(VesselPlans.ClearSweep(p,(x,y,zz) => !map.ContainsKey((x,y,zz))),"barrel sweep clearance");
                Require(!VesselPlans.ClearSweep(p,(x,y,zz) => x != 2 || y != 4 || zz != z-2),"elevated barrel obstruction");
                var gun = VesselPlans.Gun(p,z < 0,false).Single();
                Require(gun.Cell.SequenceEqual(p) && gun.Block == VesselPlans.Twin.ToString() &&
                    gun.Rotation == (z < 0 ? 2 : 0),"standalone gun orientation");
                var turret = VesselPlans.Gun(p,z < 0,true);
                Require(turret[0].Settings == null && turret[1].Grid == "@" + turret[0].Key &&
                    turret[1].DependsOn.Single() == turret[0].Key && turret[1].Cell.SequenceEqual(new[] {0,1,0}),
                    "child gun dependency without implicit focus permission");
            }
        }
        foreach (var steps in new[] {VesselPlans.Engine(new int[3]),VesselPlans.RadarMast(new int[3])})
        {
            var keys = new HashSet<string>();
            Require(steps.Select(op => string.Join(",",op.Cell)).Distinct().Count() == steps.Length,"assembly overlap");
            foreach (var op in steps)
                Require(op.DependsOn.All(keys.Contains) && keys.Add(op.Key) && Guid.TryParse(op.Block,out _),"recipe ordering");
        }

        var mast=VesselPlans.RadarMast([3,-2,8]);
        var radio=mast.Single(o=>o.Key=="radio");
        Require(radio.Orientation=="connector" && radio.Rotation==null && radio.AttachTo!.SequenceEqual(mast[0].Cell)
            && radio.DependsOn.Single()==mast[0].Key,"wireless connector must face the planned mainframe");
        Require(VesselPlans.Sections(null).SetEquals(["all"]) &&
            VesselPlans.Sections("AI, power ai").SetEquals(["ai","power"]),"system section selection");
        Invalid(()=>VesselPlans.Sections("unknown"));
        var trial = new VesselTrial();
        Invalid(() => trial.Start("compare"));
        trial.Start("baseline");
        for (int i=0;i<=20;i++) trial.Observe(i*.5,1,new VesselSample { Roll=i%2 == 0 ? -9 : 9, Draft=1.8 });
        Require(trial.Baseline is { Complete:true, Rolling:true, SteadyList:false },"oscillatory baseline");
        trial.Start("compare");
        for (int i=0;i<=20;i++) trial.Observe(11+i*.5,2,new VesselSample { Roll=6, Pitch=-6, Draft=2 });
        Require(trial.Matched && trial.Comparison is { SteadyList:true,SteadyTrim:true } && trial.Delta != null,"matched trial");
        var reference = trial.Baseline;
        trial.Start("read");
        Require(trial.Comparison?.RollMean == 6,"polling preserves the completed comparison");
        trial.Start("compare");
        Require(trial.Baseline == reference && trial.Comparison == null && trial.Delta == null,"fresh comparison retains only the baseline");
        for (int i=0;i<=20;i++) trial.Observe(22+i*.5,2,new VesselSample { Roll=1 });
        Require(trial.Matched && trial.Comparison?.RollMean == 1,"repeat trial on an unchanged vessel");
        var completed=trial.Comparison;
        trial.Start("read");
        trial.Observe(35,2,new VesselSample { Roll=9 });
        Require(trial.Window().Samples==1 && trial.Matched && trial.Comparison==completed &&
            trial.Delta!=null,"idle read lost the comparison or mixed sample windows");
        for(int i=1;i<=20;i++) trial.Observe(35+i*.5,2,new VesselSample { Roll=9 });
        Require(trial.Window().RollMean==9 && trial.Comparison==completed,"idle read replaced the comparison");
        trial.Observe(49,3,new VesselSample());
        Require(trial.Comparison==null && trial.Baseline==reference,"signature change across idle gap");
        for(int i=1;i<=20;i++) trial.Observe(49+i*.5,3,new VesselSample { Roll=1 });
        Require(trial.Matched,"new comparison after signature change");
        trial.ClearWindow();
        Require(trial.Window().Samples==0 && trial.Baseline!=null && !trial.Matched,"configuration invalidates comparison");
        trial.Observe(21.5,2,new VesselSample());
        trial.Observe(22,3,new VesselSample());
        Require(trial.Window().Samples == 1 && trial.Baseline != null && !trial.Matched,"same-count edit changed signature");
        for (int i=1;i<=20;i++) trial.Observe(22+i*.5,3,new VesselSample { Speed=5, Drive=1, Leaks=1 });
        Require(!trial.Matched && trial.Delta == null && VesselTrial.Advice(trial.Window()).Contains("leak"),"mismatched trial or flooding");
        trial.Start("reset");
        Require(trial.Baseline == null && trial.Window().Samples == 0,"trial reset");
        trial.Start("baseline");
        for (int i=0;i<20;i++) trial.Observe(33+i*.5,3,new VesselSample { Roll=4 });
        trial.Start("baseline");
        Require(trial.Baseline == null && trial.Window().Samples == 0,"restart a completed baseline");
        for (int i=0;i<20;i++) trial.Observe(43+i*.5,3,new VesselSample { Roll=2 });
        Require(trial.Baseline?.RollMean == 2,"replacement baseline uses fresh samples");
    }
}
