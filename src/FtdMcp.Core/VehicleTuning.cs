namespace FtdMcp.Core;

public sealed partial class Request
{
    public AdaptivePlan? AdaptivePlan { get; set; }
    public bool PromoteTuning { get; set; }
    public string? TuningRevision { get; set; }
    public VehicleTune? Tuning { get; set; }
}

public sealed partial class Reply
{
    public AdaptiveReadout? TuningState { get; set; }
}

public interface IAdaptivePort
{
    void ValidateAdaptive(string ship, AdaptivePlan plan, EditOp[] operations);
    void DescribeTuning(string ship, Reply reply);
    void AdaptiveTick(LiveEdits live);
    void AdaptiveEnd(string? ship);
    void ApproveAdaptive(string ship, AdaptivePlan plan, string? operationId=null);
}

public sealed class DriveTarget
{
    // VesselInspector resolves numeric IDs by value. Store the spelling used by
    // selections and blueprint export, and compare incoming edits the same way.
    private static string GridId(string value) =>
        value is { Length: <=80 } && int.TryParse(value,out int id) && id>=0 ? id.ToString() : value;
    private string grid="main";
    public string Grid { get=>grid; set=>grid=GridId(value); }
    public int[] Cell { get; set; } = Array.Empty<int>();
    public string? ExpectedBlock { get; set; }

    public void Validate()
    {
        VesselPlans.Cell(Cell);
        if (string.IsNullOrWhiteSpace(Grid) || Grid.Length>80 || Grid.StartsWith("@") || ExpectedBlock?.Length>128)
            throw new ArgumentException("Use an existing grid and a valid drive identity.");
    }

    public bool At(string? grid,int[] cell) =>
        Grid==(string.IsNullOrEmpty(grid)?"main":GridId(grid)) && Cell.SequenceEqual(cell);
}

// Planning inputs. All fractions are unitless and chosen by the caller.
public sealed class VehicleTune
{
    public double YawAssist { get; set; } = .5;
    public double ReservePercent { get; set; } = 20;
    public double? PowerLimit { get; set; }
    public double? WheelSteeringAngle { get; set; }
    public double? SurfaceScale { get; set; }
    public DriveTarget[] Exclude { get; set; } = Array.Empty<DriveTarget>();

    public void Validate()
    {
        if (!(YawAssist>=0 && YawAssist<=1 && ReservePercent>=0 && ReservePercent<=100) ||
            PowerLimit.HasValue && !(PowerLimit>0 && PowerLimit<=100) ||
            WheelSteeringAngle.HasValue && !(WheelSteeringAngle>=0 && WheelSteeringAngle<=90) ||
            SurfaceScale.HasValue && !(SurfaceScale>=0 && SurfaceScale<=1))
            throw new ArgumentException("Use finite yaw and surface fractions 0–1, reserve 0–100%, positive power limit and steering angle 0–90 degrees.");
        if (Exclude==null || Exclude.Length>256) throw new ArgumentException("Use up to 256 drive exclusions.");
        foreach (var d in Exclude) (d??throw new ArgumentException("Missing drive exclusion.")).Validate();
    }
}

// No open-ended authorization. The selected drives and both ends of each allowed
// interval are explicit. A new block at the same cell never inherits permission.
public sealed class AdaptivePlan
{
    public string Profile { get; set; } = "";
    public DriveTarget[] Drives { get; set; } = Array.Empty<DriveTarget>();
    public double ReservePercent { get; set; } = 20;
    public double MinPowerFraction { get; set; } = .7;
    public double MaxPowerFraction { get; set; } = 1;
    public double? MaxYawAssist { get; set; }
    public double? TargetTurnRate { get; set; }
    public int SampleSeconds { get; set; } = 5;

    public void Validate()
    {
        VehicleProfiles.Get(Profile);
        if (Drives==null || Drives.Length is <1 or >256) throw new ArgumentException("Select 1–256 specific drives for adaptation.");
        var seen=new HashSet<string>();
        foreach(var drive in Drives)
        {
            (drive??throw new ArgumentException("Missing drive.")).Validate();
            if (!seen.Add(drive.Grid+"/"+string.Join(",",drive.Cell))) throw new ArgumentException("Duplicate adaptive target.");
        }
        if (!(ReservePercent>=0 && ReservePercent<=100 && MinPowerFraction>0 && MinPowerFraction<=1 &&
            MaxPowerFraction>=1 && MaxPowerFraction<=2 && SampleSeconds>=2 && SampleSeconds<=120) ||
            MaxYawAssist.HasValue && !(MaxYawAssist>=0 && MaxYawAssist<=1) ||
            TargetTurnRate.HasValue && !(MaxYawAssist.HasValue && TargetTurnRate>0 && TargetTurnRate<=180))
            throw new ArgumentException("Invalid adaptive limits. Bound power around 1, yaw 0–1, target turn rate 0–180 degrees/s with yaw permission, and sample interval 2–120 seconds.");
    }
}

public sealed class AdaptiveReadout
{
    public string Profile { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Status { get; set; } = "";
    public int Tracked { get; set; }
    public int Compensating { get; set; }
    public string? OperationId { get; set; }
}

public static class DriveMix
{
    // Positive FtD yaw is starboard. Forward port thrust contributes positive yaw.
    // Normalize by the outermost usable lever and split stacked thrust at one station.
    public static double Yaw(double lever,double outer,double strength,int stacked)
    {
        if (outer<=.001 || Math.Abs(lever)<.05 || stacked<1 || !(strength>=0 && strength<=1)) return 0;
        return Math.Round(Math.Max(-1,Math.Min(1,lever/outer))*strength/stacked,5);
    }

    public static double BudgetFactor(double available,double min,double max,Func<double,double> draw)
    {
        if (draw(min)>available) return min;
        if (draw(max)<=available) return max;
        for (int i=0;i<24;i++)
        {
            double mid=(min+max)/2;
            if (draw(mid)<=available) min=mid;
            else max=mid;
        }
        return min;
    }

    public static double WrappedRate(double prior,double heading,double elapsed) =>
        elapsed<=0?0:((heading-prior+540)%360-180)/elapsed;
}
