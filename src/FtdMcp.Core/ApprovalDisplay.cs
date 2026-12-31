using System.Globalization;

namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
    // The in-game banner stays up while an offer waits. Chat and voice add the approval prompt.
    public string? OfferBanner()
    {
        SyncActor();
        return Offered() is Batch b ? OfferSummary(b)?.TrimEnd() : null;
    }

    private Batch? Offered(string? ship=null)
    {
        if (drafts.Count!=1) return null;
        var b=drafts.Values.Single();
        return b.Receipt.Status=="preview" && (ship==null || ship==b.Ship) ? b : null;
    }

    private string? OfferSummary(Batch b)
    {
        string name;
        try { name=port.Name(b.Ship); } catch (ArgumentException) { return null; }
        return (b.Requester==null ? "" : $"Host review for {b.Requester} | ")+
            $"{name} [{b.Ship.Substring(0,Math.Min(8,b.Ship.Length))}], {b.Ops.Length} step(s). "+
            (b.Ops.Any(o=>o.Action is not ("place" or "prefab")) ? "Changes existing work. " : "")+
            OfferLimits(b);
    }

    private static string OfferLimits(Batch b)
    {
        static string Amount(double n)=>n.ToString("G6",CultureInfo.InvariantCulture);
        var text="Plan "+b.Id.Substring(0,Math.Min(12,b.Id.Length))+". Estimate "+Amount(b.Estimate)+
            (b.Budget.HasValue?", cap "+Amount(b.Budget.Value):", no spending cap")+" materials. ";
        if (b.Policy is AdaptivePlan p)
        {
            text+="Adaptive "+p.Profile+", "+p.Drives.Length+" drive(s), power "+
                Amount(p.MinPowerFraction*100)+"–"+Amount(p.MaxPowerFraction*100)+"% of baseline, "+
                Amount(p.ReservePercent)+"% reserve, "+
                (p.MaxYawAssist.HasValue?"yaw up to "+Amount(p.MaxYawAssist.Value):"yaw unchanged")+
                (p.TargetTurnRate.HasValue?", target "+Amount(p.TargetTurnRate.Value)+"°/s":"")+
                ", sample every "+p.SampleSeconds+" s. ";
        }
        return text;
    }
}
