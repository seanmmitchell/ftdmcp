namespace FtdMcp.Core;

public sealed class VesselSample
{
    public double SignedSpeed, Heading, Altitude;
    public int Steering;
    public double Roll, Pitch, Speed, Drive, Draft, Wave, Flooded, FreePower, Ammo, Fuel;
    public int Leaks;
    public bool PumpPending;
}

public sealed class VesselWindow
{
    public double SignedSpeedMean,AltitudeMean,AltitudeSpan,TurnRateMean;
    public int PortInputSamples,StarboardInputSamples;
    public int Samples;
    public double Seconds, RollMean, RollSpan, PitchMean, PitchSpan, SpeedMean, DriveMean, DraftMean,
        WaveSpan, MaxFlooded, MinFreePower, AmmoChange, FuelChange;
    public int MaxUnderwaterLeaks;
    public bool PumpPending, Stationary, SteadyList, SteadyTrim, Rolling, ExcessiveHeel;
    public bool Complete => Samples >= 20 && Seconds >= 9.5;
}

// A nonblocking trial. A reference window survives an edit, while samples in progress never do.
public sealed class VesselTrial
{
    private readonly Queue<(double time,VesselSample s)> samples = new();
    private long? revision;
    private double last = double.NegativeInfinity;
    public string Phase { get; private set; } = "observing";
    public VesselWindow? Baseline { get; private set; }
    public VesselWindow? Comparison { get; private set; }

    // Configuration edits can change the ship's behaviour without changing its geometry.
    // Discard mixed samples and preserve a completed reference for the next comparison.
    public void ClearWindow()
    {
        samples.Clear();
        last = double.NegativeInfinity;
        Comparison = null;
    }

    public void Start(string plan)
    {
        if (plan == "reset")
        {
            ClearWindow();
            Baseline = null;
            Phase = "observing";
        }
        else if (plan == "baseline" && (Phase != "baseline" || Baseline != null))
        {
            ClearWindow();
            Baseline = null;
            Phase = "baseline";
        }
        else if (plan == "compare")
        {
            if (Baseline == null) throw new ArgumentException("Collect a baseline for ten simulation seconds before comparing.");
            if (Phase == "compare" && Comparison == null) return;
            ClearWindow();
            Phase = "compare";
        }
    }

    public void Observe(double time, long signature, VesselSample s)
    {
        if (revision != signature || time < last)
        {
            ClearWindow();
            revision = signature;
        }
        // An idle watch interrupts sampling, but its completed comparison is
        // still valid until the next trial, edit or time reset.
        else if (time - last > 2) samples.Clear();
        if (time - last < .48 || double.IsNaN(s.Roll) || double.IsNaN(s.Pitch) ||
            double.IsInfinity(s.Roll) || double.IsInfinity(s.Pitch)) return;
        last = time;
        samples.Enqueue((time,s));
        if (samples.Count > 21) samples.Dequeue();
        if (samples.Count < 20 || time - samples.Peek().time < 9.5) return;
        if (Phase == "baseline" && Baseline == null) Baseline = Window();
        if (Phase == "compare" && Comparison == null) Comparison = Window();
    }

    public VesselWindow Window()
    {
        if (samples.Count == 0) return new VesselWindow();
        var data = samples.Select(x => x.s).ToList();
        var timed=samples.ToArray();
        double heading=0;
        for (int i=1;i<timed.Length;i++)
            heading+=DriveMix.WrappedRate(timed[i-1].s.Heading,timed[i].s.Heading,1);
        double Mean(Func<VesselSample,double> field) => Math.Round(data.Average(field),3);
        double Span(Func<VesselSample,double> field) => Math.Round(data.Max(field)-data.Min(field),3);
        bool Bias(Func<VesselSample,double> field) =>
            data.Count(x => field(x) >= 5) >= data.Count*.8 || data.Count(x => field(x) <= -5) >= data.Count*.8;
        return new VesselWindow
        {
            Samples = data.Count, Seconds = Math.Round(last - samples.Peek().time,2),
            SignedSpeedMean=Mean(s=>s.SignedSpeed),AltitudeMean=Mean(s=>s.Altitude),AltitudeSpan=Span(s=>s.Altitude),
            TurnRateMean=Math.Round(heading/Math.Max(.001,last-samples.Peek().time),3),
            PortInputSamples=data.Count(s=>s.Steering<0),StarboardInputSamples=data.Count(s=>s.Steering>0),
            RollMean = Mean(s => s.Roll), PitchMean = Mean(s => s.Pitch),
            RollSpan = Span(s => s.Roll), PitchSpan = Span(s => s.Pitch),
            DriveMean = Mean(s => s.Drive), SpeedMean = Mean(s => s.Speed), DraftMean = Mean(s => s.Draft),
            WaveSpan = Span(s => s.Wave), MaxFlooded = data.Max(s => s.Flooded),
            MaxUnderwaterLeaks = data.Max(s => s.Leaks), MinFreePower = data.Min(s => s.FreePower),
            AmmoChange = Math.Round(data.Last().Ammo - data.First().Ammo,3),
            FuelChange = Math.Round(data.Last().Fuel - data.First().Fuel,3),
            PumpPending = data.Any(s => s.PumpPending),
            Stationary = data.All(s => s.Speed < 1 && Math.Abs(s.Drive) < .05),
            SteadyList = Bias(s => s.Roll), SteadyTrim = Bias(s => s.Pitch),
            Rolling = data.Any(s => s.Roll >= 8) && data.Any(s => s.Roll <= -8),
            ExcessiveHeel = data.Any(s => Math.Abs(s.Roll) > 40 || Math.Abs(s.Pitch) > 40)
        };
    }

    public bool Matched => Baseline != null && Comparison != null &&
        Baseline.Stationary == Comparison.Stationary && Math.Abs(Baseline.DriveMean - Comparison.DriveMean) < .1 &&
        Math.Abs(Baseline.WaveSpan - Comparison.WaveSpan) < .5 &&
        !Baseline.PumpPending && !Comparison.PumpPending;

    public object? Delta => !Matched ? null : new
    {
        RollSpan = Comparison!.RollSpan - Baseline!.RollSpan, PitchSpan = Comparison.PitchSpan - Baseline.PitchSpan,
        AbsoluteList = Math.Abs(Comparison.RollMean) - Math.Abs(Baseline.RollMean),
        AbsoluteTrim = Math.Abs(Comparison.PitchMean) - Math.Abs(Baseline.PitchMean),
        Draft = Comparison.DraftMean - Baseline.DraftMean, Speed = Comparison.SpeedMean - Baseline.SpeedMean,
        FreePower = Comparison.MinFreePower - Baseline.MinFreePower, Flooding = Comparison.MaxFlooded - Baseline.MaxFlooded
    };

    public static string Advice(VesselWindow w)
    {
        if (!w.Complete) return "Hold conditions steady for ten simulation seconds and inspect again.";
        if (w.PumpPending) return "Wait for compartment recalculation and repeat the trial.";
        if (w.MaxUnderwaterLeaks > 0 || w.MaxFlooded > .05)
            return "Check the affected pump, open hatches and damaged shell. Resolve leaks before moving ballast.";
        if (w.ExcessiveHeel) return "Severe heel or trim. Check reserve buoyancy and damage on a copy before adding weight.";
        if (!w.Stationary) return "Repeat at rest to isolate static balance. Under power check thrust height, left/right thrust and steering.";
        if (w.SteadyList) return "Sustained list. Check asymmetric loads and move existing weight toward the high side.";
        if (w.SteadyTrim) return "Sustained trim. Move weight away from the lower end and recheck propeller immersion.";
        if (w.Rolling) return "Roll crossed eight degrees both ways. Lower existing loads first. Test low symmetric ballast only with adequate reserve buoyancy.";
        return "No persistent five-degree list or trim or large roll reversal in this short window. Repeat after loading and underway.";
    }
}
