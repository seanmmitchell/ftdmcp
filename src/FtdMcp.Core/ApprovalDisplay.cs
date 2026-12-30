using System.Globalization;

namespace FtdMcp.Core;

public sealed partial class LiveEdits
{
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
