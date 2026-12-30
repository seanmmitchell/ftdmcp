using System.Diagnostics;

namespace FtdMcp.Core;

public sealed partial class Reply
{
    // In-memory measurements for this operation alone. A new ID starts a fresh window.
    public PlanTiming? Timing { get; set; }
}

public sealed class PlanTiming
{
    public double WallMs { get; set; }
    public double? GameSeconds { get; set; }
    public double WorkMs { get; set; }
    public double? FirstDispatchMs { get; set; }
    public int FrameSamples { get; set; }
    public double? FrameP95Ms { get; set; }
    public double WorstFrameMs { get; set; }
    public int Dispatches { get; set; }
    public int SharedNativeCommands { get; set; }
    public int LargestDispatch { get; set; }
    public int VerificationFrames { get; set; }
    public bool Finished { get; set; }
}

public interface ISimulationClock { double GameSeconds { get; } }

public sealed partial class LiveEdits
{
    // The interval between Update calls includes other game work. WorkMs isolates our
    // scheduler. No allocations per sample. Release the histogram once the batch settles.
    private sealed class TimingWindow
    {
        private readonly long start=Stopwatch.GetTimestamp();
        private readonly double? gameStart;
        private int[]? histogram=new int[1025];
        private int samples,dispatches,groups,largest,pending;
        private long work;
        private double worst;
        private bool first=true;
        private double? firstDispatch,p95;
        private long? ended;
        private double? gameEnd;
        private static double Milliseconds(long ticks)=>ticks*1000d/Stopwatch.Frequency;

        public TimingWindow(ILivePort port) => gameStart=(port as ISimulationClock)?.GameSeconds;

        public void Observe(double interval,bool verifying)
        {
            // The first interval starts before the accepted operation.
            if (first) { first=false; return; }
            if (histogram==null || interval<=0) return;
            if (verifying) pending++;
            samples++;
            worst=Math.Max(worst,interval);
            histogram[(int)Math.Min(1024,Math.Ceiling(interval*4))]++;
        }

        public void Sent(EditStep[] outcomes)
        {
            firstDispatch??=Milliseconds(Stopwatch.GetTimestamp()-start);
            dispatches++;
            largest=Math.Max(largest,outcomes.Length);
            if (outcomes.Length>1 && outcomes[0].Group!=null) groups++;
        }

        public void Record(long began,ILivePort port,bool completed)
        {
            long now=Stopwatch.GetTimestamp();
            work+=now-began;
            if (!completed || histogram==null) return;
            ended=now;
            gameEnd=(port as ISimulationClock)?.GameSeconds;
            // Report nearest rank rounded up in 0.25 ms bins. For the overflow
            // bin use the actual maximum as a conservative upper bound.
            long rank=((long)samples*95+99)/100;
            for (int i=0;rank>0 && i<histogram.Length;i++)
                if ((rank-=histogram[i])<=0) p95=i==1024?worst:Math.Min(worst,i*0.25);
            histogram=null;
        }

        public PlanTiming Read(ILivePort port) => new()
        {
            WallMs=Milliseconds((ended??Stopwatch.GetTimestamp())-start),
            GameSeconds=(ended.HasValue?gameEnd:(port as ISimulationClock)?.GameSeconds)-gameStart,
            WorkMs=Milliseconds(work),FirstDispatchMs=firstDispatch,FrameSamples=samples,
            FrameP95Ms=p95,WorstFrameMs=worst,Dispatches=dispatches,SharedNativeCommands=groups,
            LargestDispatch=largest,VerificationFrames=pending,Finished=ended.HasValue
        };
    }
}
