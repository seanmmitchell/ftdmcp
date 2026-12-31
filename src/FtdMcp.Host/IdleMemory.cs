namespace FtdMcp.Host;

// One quiet-period check per burst, shared by all sessions in this companion.
// Never run in the Unity mod. Small heaps stay under the normal .NET GC policy.
internal static class IdleMemory
{
    private const int QuietMs=30000;
    private const long MiB=1024*1024;
    private static readonly Timer timer;
    private static int active;
    private static long checkAt,nextCollection;

    // A burst during cooldown still needs a check even if this is the last call for hours.
    internal static long CheckAt(long lastActivity,long nextAllowed) =>
        Math.Max(lastActivity+QuietMs,nextAllowed);

    static IdleMemory()
    {
        // A long-lived timer must not root the first client's execution context.
        using (ExecutionContext.SuppressFlow()) timer=new Timer(Check);
    }

    public static void Begin()
    {
        lock (timer) active++;
    }

    public static void End()
    {
        lock (timer)
        {
            if (--active!=0) return;
            long now=Environment.TickCount64;
            checkAt=CheckAt(now,nextCollection);
            timer.Change(checkAt-now,Timeout.Infinite);
        }
    }

    private static void Check(object? state)
    {
        lock (timer)
        {
            long now=Environment.TickCount64;
            if (active!=0 || checkAt==0) return;
            if (now<checkAt)
            {
                // An earlier callback may already be queued when a new request resets the timer.
                timer.Change(checkAt-now,Timeout.Infinite);
                return;
            }
            checkAt=0;
            var info=GC.GetGCMemoryInfo();
            long heap=Math.Max(info.TotalCommittedBytes,GC.GetTotalMemory(false));
            if (heap<64*MiB || heap<128*MiB && info.MemoryLoadBytes<info.HighMemoryLoadThresholdBytes) return;
            nextCollection=now+300000;
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,blocking:true,compacting:true);
        }
    }
}
