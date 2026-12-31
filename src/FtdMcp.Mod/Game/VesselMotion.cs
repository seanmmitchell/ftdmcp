using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private sealed class Watch
    {
        public readonly VesselTrial Trial = new();
        public float Until, Next;
    }

    private readonly Dictionary<MainConstruct,Watch> watches = new();
    private float nextTick;

    internal EditStep AfterCommand(MainConstruct ship,EditStep result)
    {
        if (result.Status is "pending" or "partial" or "unknown") InvalidateRegionPages();
        if (result.Status is "pending" or "unknown" && watches.TryGetValue(ship,out var watch))
        {
            watch.Trial.ClearWindow();
            watch.Next=0;
        }
        return result;
    }

    public void Reset()
    {
        InvalidateRegionPages();
        selections.Clear();
        materials=null;
        watches.Clear();
        combat.Clear();
        networks.Clear();
        index = null;
        snapshots.Clear();
        regionMaps.Clear();
        ResetEngineering();
        nextTick = 0;
    }

    public void Tick()
    {
        float now = Time.time;
        SampleCombat(now);
        if (watches.Count == 0 || now < nextTick) return;
        nextTick = now + .1f;
        foreach (var entry in watches.ToArray())
        {
            var c = entry.Key;
            try
            {
                if (c == null || c.Destroyed || !GAME_STATE.HasTeam || c.Team != GAME_STATE.MyTeam ||
                    c.GetForce()?.IsInPlay != true || now > entry.Value.Until + 600)
                    watches.Remove(c!);
                else if (now <= entry.Value.Until && now >= entry.Value.Next) Record(c,entry.Value,now);
            }
            catch (Exception) { watches.Remove(c!); }
        }
    }

    private static long Signature(MainConstruct c)
    {
        // Detect same-count swaps and repairs as well as changes on child grids. Bound the
        // observation work on very large constructs. This value is never used for edit authority.
        long stamp = c.PersistentBlockIndex;
        void Mix(int n) => stamp = unchecked(stamp * 1000003 + n);
        void MixGrid(AllConstruct grid)
        {
            var data = grid.AllBasicsRestricted;
            Mix(grid.PersistentSubConstructIndex);
            Mix(data.GetNumberAliveBlocks());
            Mix(data.GetNumberDeadBlocks());
            var blocks = data.AliveAndDead.Blocks;
            int budget = grid.IsMain ? 8192 : 256;
            int stride = Math.Max(1,(blocks.Count+budget-1)/budget);
            for (int i=0; i<blocks.Count; i+=stride)
            {
                var b = blocks[i];
                if (b==null || b.IsDeleted) continue;
                Mix(b.GetHashCode());
                Mix(b.LocalPosition.GetHashCode());
                Mix(b.IsAlive ? b.itemNumber : -1);
                Mix(b.LocalRotation.GetHashCode());
            }
        }
        MixGrid(c);
        foreach (var grid in c.AllBasicsRestricted.AllSubconstructsBelowUs.Take(32))
            if (grid != null && !grid.Destroyed) MixGrid(grid);
        return stamp;
    }

    private static void Record(MainConstruct ship, Watch w, float now)
    {
        var mass = ship.PartPhysicsRestricted.TotalMassInterface;
        var pumps = ship.iBlockTypeStorage.OnlyAirPumpStore;
        var s = new VesselSample
        {
            SignedSpeed=Vector3.Dot(ship.Velocity,ship.SafeForward),Heading=ship.Yaw,Altitude=ship.AltitudeOfComAboveMeanSeaLevel,
            Steering=(ship.AdvStimuliiRestricted.GetLast(BrilliantSkies.Common.Controls.AdvStimulii.enumStimulus.right)?1:0)-
                (ship.AdvStimuliiRestricted.GetLast(BrilliantSkies.Common.Controls.AdvStimulii.enumStimulus.left)?1:0),
            Roll = ship.Roll, Pitch = ship.Pitch, Speed = ship.Velocity.magnitude,
            Drive = ship.AdvStimuliiRestricted.Primary, FreePower = ship.PowerUsageCreationAndFuelRestricted.Power,
            Ammo = ship.StorageRestricted.Ammo.CheckQuantity(), Fuel = ship.StorageRestricted.Fuel.CheckQuantity(),
            Wave = ship.AltitudeOfComAboveMeanSeaLevel - ship.AltitudeOfComAboveSeaWaveLevel,
            // Upright approximation, from the main grid's lowest occupied face to mean sea level.
            Draft = Math.Max(0,mass.LCOM.y - ship.AllBasicsRestricted.GetMin().y + .5 - ship.AltitudeOfComAboveMeanSeaLevel)
        };
        foreach (var pump in pumps.CopyToList())
        {
            s.Flooded = Math.Max(s.Flooded,pump.FloodedFraction);
            s.Leaks += pump.UnderwaterLeaks;
            s.PumpPending |= pump.RecalculationNeeded != AirPumpRecalcReason.None;
        }
        w.Trial.Observe(now,Signature(ship),s);
        w.Next = now + .48f;
    }

    private VesselTrial Observe(MainConstruct ship, string plan)
    {
        if (!watches.TryGetValue(ship,out var w))
        {
            if (watches.Count >= 8) watches.Remove(watches.OrderBy(p => p.Value.Until).First().Key);
            watches.Add(ship,w = new Watch());
        }
        w.Trial.Start(plan);
        w.Until = Time.time + 24;
        Record(ship,w,Time.time);
        return w.Trial;
    }

    private static object Motion(MainConstruct ship, VesselTrial trial, VesselWindow window,string? profile=null)
    {
        var mass = ship.PartPhysicsRestricted.TotalMassInterface;
        return new
        {
            trial.Phase, Current = window, trial.Baseline, trial.Comparison, trial.Matched, trial.Delta,
            Advice = profile==null || profile=="surface_ship" ? VesselTrial.Advice(window) : VehicleProfiles.Get(profile).Guidance,
            HeadingDegrees=Round(ship.Yaw),SignedSpeedMps=Round(Vector3.Dot(ship.Velocity,ship.SafeForward)),
            SteeringEvidence="Port and starboard samples count the last left/right input reported by FtD. AI or alternate bindings may not appear. Compare turn rate in degrees/s under a sustained input.",
            Instructions = "Use baseline, hold conditions for ten simulation seconds, then run compare after a change. Poll inspect_systems without a plan. Reset clears both windows. Match drive and waves, direction, load and firing conditions manually.",
            Notes = "Degrees, seconds, metres and m/s. Draft is an upright main-grid estimate. Matching checks drive, stationary state, pump recalculation and sampled wave range. Geometry signatures sample very large ships.",
            MassKg = Round(mass.TotalMass.Kg), CenterOfMassLocal = Vector(mass.LCOM),
            RollDegrees = Round(ship.Roll), PitchDegrees = Round(ship.Pitch), SpeedMps = Round(ship.Velocity.magnitude),
            Pumps = ship.iBlockTypeStorage.OnlyAirPumpStore.CopyToList().Take(PageSize).Select(p => new
            {
                Cell = Point(p.LocalPosition), Enabled = p.IsTurnedOn(), p.UnderwaterLeaks,
                p.FloodedVolume, p.FloodedFraction, p.FullVolumeProvidingBuoyancy, Pending = p.RecalculationNeeded.ToString()
            }).ToArray()
        };
    }
}
