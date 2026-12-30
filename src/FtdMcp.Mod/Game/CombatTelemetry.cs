using System.Reflection;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    // FtD exposes the missile counter publicly. The APS tooltip uses this non-public property.
    // If it disappears, report unavailable counts instead of guessing from TimeSinceFired.
    private static readonly PropertyInfo? ApsCounter=typeof(AdvCannonFiringPiece).GetProperty("HitCounter",
        BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);

    private sealed class Trace
    {
        public Block Source=null!;
        public object Location=null!;
        public int? Shots,Hits;
        public int LastShots, LastHits, Ready, Reloads, Resets;
        public bool Seen, Lost;
        public float? FirstShot, LastShot, LastReload;
        public void Sample(float elapsed)
        {
            if (Lost || Source==null || !Source.IsAlive || Source.IsDeleted) { Lost=true; return; }
            HitCounter? counter=null;
            int ready=0;
            if (Source is AdvCannonFiringPiece g)
            {
                counter=ApsCounter?.GetValue(g) as HitCounter;
                ready=g.Node?.ShellRacks?.ShellCount ?? 0;
            }
            else if (Source is LaunchpadAbstract pad)
            {
                counter=pad.HitCounter;
                ready=Enumerable.Range(0,pad.MissileTubes.Count).Count(pad.TubeLoaded);
            }
            if (counter!=null)
            {
                int n=counter.ShotsFired, h=counter.ShotsHit;
                int fired=Seen ? CombatRules.Delta(LastShots,n) : 0;
                Shots=(Shots??0)+fired;
                Hits=(Hits??0)+(Seen ? CombatRules.Delta(LastHits,h) : 0);
                if (Seen && (n<LastShots || h<LastHits)) Resets++;
                if (fired>0) { FirstShot??=elapsed; LastShot=elapsed; }
                LastShots=n;
                LastHits=h;
            }
            if (Seen && ready>Ready) { Reloads++; LastReload=elapsed; }
            Ready=ready;
            Seen=true;
        }

        public object Summary(float elapsed) => new { Block=Location,Shots,Hits,Ready,Resets,Lost,
            ObservedRpm=Shots.HasValue && elapsed>0 ? Round(Shots.Value*60d/elapsed) : (double?)null,
            FirstShot,LastShot,ObservedRefills=Reloads,LastReload };
    }

    private sealed class Log
    {
        public string ShipId="";
        public float Start,Until,Next,Elapsed;
        public bool Stopped;
        public string? Error;
        public readonly List<Trace> Sources=new();
        public readonly List<object> Samples=new();

        public void Record(MainConstruct ship,float now)
        {
            Elapsed=now-Start;
            foreach (var t in Sources) t.Sample(Elapsed);
            Samples.Add(new { Seconds=Round(Elapsed), Speed=Round(ship.Velocity.magnitude),
                AliveBlocks=ship.AllBasicsRestricted.GetNumberAliveBlocksIncludingSubConstructables(),
                Ammo=ship.StorageRestricted.Ammo.CheckQuantity(), FreePower=ship.PowerUsageCreationAndFuelRestricted.Power,
                Shots=Sources.All(t=>t.Shots.HasValue) ? Sources.Sum(t=>t.Shots) : null,
                Hits=Sources.All(t=>t.Hits.HasValue) ? Sources.Sum(t=>t.Hits) : null,
                Ready=Sources.Sum(t=>t.Ready),ObservedRefills=Sources.Sum(t=>t.Reloads),
                ByWeapon=Sources.Select(t=>new int?[]{t.Shots,t.Hits,t.Ready,t.Reloads}).ToArray() });
            Next=now+.25f;
            Stopped|=now>=Until || Samples.Count>=1202;
        }
    }

    private readonly Dictionary<MainConstruct,Log> combat=new();
    private void SampleCombat(float now)
    {
        if (combat.Count==0) return;
        foreach (var entry in combat.ToArray())
        {
            var c=entry.Key;
            var log=entry.Value;
            try
            {
                if (c==null || c.Destroyed || !GAME_STATE.HasTeam || c.Team!=GAME_STATE.MyTeam ||
                    c.GetForce()?.IsInPlay!=true || now>log.Until+600 || now<log.Start) combat.Remove(c!);
                else if (!log.Stopped && (now>=log.Next || now>=log.Until)) log.Record(c,now);
            }
            catch (Exception ex) { log.Stopped=true; log.Error=ex.Message; }
        }
    }

    private Reply Combat(MainConstruct ship,AllConstruct grid,Request r)
    {
        string mode=r.Plan?.ToLowerInvariant() ?? "read";
        if (mode=="reset") { combat.Remove(ship); return Reply.Success("Cleared this vessel's trial."); }
        if (mode=="start")
        {
            if (r.DurationSeconds is <1 or >300) return Reply.Fail("Use 1–300 game seconds.");
            if (!combat.ContainsKey(ship) && combat.Count>=4) return Reply.Fail("Reset a trial before starting another.");
            var log=new Log { ShipId=r.ShipId!,Start=Time.time,Until=Time.time+r.DurationSeconds };
            var target=r.Cell==null ? null : Target(grid,r.Cell);
            IEnumerable<Block> sources=target==null ? ship.MainWeaponsRestricted.GetAllWeapons().Cast<Block>() : new[]{target};
            foreach (var b in sources.Distinct())
            {
                if (b is AdvCannonFiringPiece or LaunchpadAbstract) log.Sources.Add(new Trace { Source=b, Location=Locator(b) });
                if (b is MissileControl ctl)
                    foreach (var pad in Pads(ctl)) log.Sources.Add(new Trace { Source=pad,Location=Locator(pad) });
                if (log.Sources.Count>64) return Reply.Fail("More than 64 sources. Target an individual firing piece or missile bank.");
            }
            if (log.Sources.Count==0) return Reply.Fail("No APS firing pieces or connected missile pads in this selection.");
            log.Record(ship,Time.time);
            combat[ship]=log;
        }
        else if (mode is not ("stop" or "read")) return Reply.Fail("Choose start, read, stop or reset.");
        if (!combat.TryGetValue(ship,out var trial) || trial.ShipId!=r.ShipId) return Reply.Fail("Start a trial for this live ship.");
        if (mode=="stop" && !trial.Stopped)
        {
            if (Time.time>trial.Start+trial.Elapsed) trial.Record(ship,Time.time);
            trial.Stopped=true;
        }
        return Data("Native shot and hit counter deltas. Hits can arrive after the firing window. Refills are observed increases in ready rounds. ByWeapon follows source order [shots, hits, ready, refill events].",
            new { trial.ShipId,trial.Stopped,trial.Error,Seconds=Round(trial.Elapsed), Window=trial.Until-trial.Start,
                Sources=trial.Sources.Select(t=>t.Summary(trial.Elapsed)).ToArray(), Count=trial.Samples.Count,
                Samples=trial.Samples.Skip(r.Offset).Take(PageSize).ToArray() }, Next(r.Offset,trial.Samples.Count));
    }
}
