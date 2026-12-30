using System.Globalization;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    internal static string ScaleText(double value) => ((float)value).ToString("R",CultureInfo.InvariantCulture);
    private static double Reserve(Request r)=>Math.Max(r.Tuning!.ReservePercent,r.Brief?.MinimumPowerReservePercent??0);
    private static bool Locked(Request r,string grid,int[] cell) =>
        r.Tuning!.Exclude.Any(d=>d.At(grid,cell)) || r.Brief?.LockedDrives?.Any(d=>d.At(grid,cell))==true;

    internal static Dictionary<string,string> ForwardSettings(double scale,double yaw,int direction) =>
        new() { ["powerScale"]=ScaleText(scale),["autoControl"]="Off",
            ["mainScale"]=ScaleText(direction),["forwardScale"]=ScaleText(direction),["yawScale"]=ScaleText(yaw),
            ["forwardResponse"]="Instant",["mainResponse"]="Instant",["yawResponse"]="Instant" };

    internal static void AddDriveChange(Block b,Dictionary<string,string> desired,List<EditOp> ops,List<string> issues)
    {
        var locks=new List<string>();
        var current=NativeEditor.VehicleSettings(b,locks);
        bool Matches(KeyValuePair<string,string> pair)=>current.TryGetValue(pair.Key,out var value) &&
            (value==pair.Value || float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var old) &&
                float.TryParse(pair.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var goal) && Math.Abs(old-goal)<.00001);
        var delta=desired.Where(p=>!Matches(p)).ToDictionary(p=>p.Key,p=>p.Value);
        if (delta.Count==0) return;
        try
        {
            if (locks.Any(delta.ContainsKey)) throw new ArgumentException("Drive setting locked.");
            var op=Suggest(b,delta,ops.Count);
            op.ExpectedBlock=NativeEditor.AssemblyRevision(b);
            ops.Add(op);
        }
        catch(ArgumentException ex) { issues.Add(b.item.ComponentId.Name+" at "+string.Join(",",Point(b.LocalPosition))+" skipped. "+ex.Message); }
    }

    internal static int Stack(double[] levers,double lever)=>Math.Max(1,levers.Count(v=>Math.Abs(v-lever)<.05));

    internal sealed class Drive
    {
        public readonly BlockWithPropulsion Unit;
        public double Power;
        public readonly int Direction;
        public readonly double Lever;
        public Drive(BlockWithPropulsion unit,MainConstruct ship)
        {
            Unit=unit;
            Power=unit.Propulsion.PowerScale.Us;
            var f=unit.LocalInHullPropulsionActualForwards;
            var point=unit.Propulsion.ThrusterPosition;
            Direction=unit is DriveWheel ? 1 : Math.Abs(f.z)>.90?Math.Sign(f.z):0;
            Lever=unit is DriveWheel?0:point.z*f.x-point.x*f.z;
        }
        public double Draw(double power)=>Unit.MaxThrust*PropulsionConstants.PowerUseFactor((float)power)/Efficiency(Unit);
    }

    internal static IEnumerable<BlockWithPropulsion> Engines(MainConstruct ship)
    {
        var store=ship.iBlockTypeStorage.PropulsionStore;
        var seen=new HashSet<BlockWithPropulsion>();
        for (int i=0;i<store.Count;i++)
            if (store.GetBlockAsBlock(i) is BlockWithPropulsion d && d.IsAlive && !d.IsDeleted &&
                d.Propulsion?.PowerScale!=null && Efficiency(d)>0 && seen.Add(d)) yield return d;
    }

    internal static double DriveHeadroom(MainConstruct ship,double reserve)
    {
        var balance=new DriveBudget(ship);
        return balance.Balance-balance.Capacity*reserve/100;
    }

    private static List<Drive> DriveBank(MainConstruct ship,Request r,IEnumerable<Propeller> mounted,List<string> warnings)
    {
        var result=new List<Drive>();
        foreach(var unit in Engines(ship))
        {
            if (unit is Propeller p && mounted.Contains(p)) continue;
            var grid=(AllConstruct)unit.GetConstructableOrSubConstructable();
            var entry=new Drive(unit,ship);
            if (entry.Direction==0 || entry.Power<=0 || Locked(r,GridId(grid),Point(unit.LocalPosition))) continue;
            var locks=new List<string>();
            NativeEditor.VehicleSettings(unit,locks);
            if (locks.Count!=0 || !grid.IsMain)
            {
                warnings.Add("Retaining locked or movable-grid propulsion at "+GridId(grid)+" / "+string.Join(",",Point(unit.LocalPosition))+".");
                continue;
            }
            result.Add(entry);
        }
        return result;
    }

    private static void PlanBank(List<Drive> bank,VehicleTune tune,List<EditOp> ops,List<string> messages,double factor,double[]? levers=null)
    {
        if (bank.Count==0) return;
        levers??=bank.Select(d=>d.Lever).ToArray();
        double outer=levers.Max(x=>Math.Abs(x));
        foreach(var d in bank)
        {
            var scale=Math.Min(d.Power*factor,tune.PowerLimit??double.MaxValue);
            if (scale<=0) continue;
            var settings=ForwardSettings(scale,DriveMix.Yaw(d.Lever,outer,tune.YawAssist,Stack(levers,d.Lever)),d.Direction);
            if (d.Unit is DriveWheel)
            {
                // Wheels keep their native forward/reverse mapping. Steering has a dedicated controller.
                settings=new() { ["powerScale"]=ScaleText(scale) };
                if (d.Unit is TurnWheel && tune.WheelSteeringAngle.HasValue)
                    settings["wheelSteeringAngle"]=ScaleText(tune.WheelSteeringAngle.Value);
            }
            AddDriveChange(d.Unit,settings,ops,messages);
        }
    }

    private static void PlanControls(MainConstruct ship,Request r,List<EditOp> ops,List<string> warnings)
    {
        string profile=r.Plan!.Trim().ToLowerInvariant();
        foreach (var block in SurveyBlocks(ship))
        {
            if (!block.IsAlive || !ReferenceEquals(block.GetConstructableOrSubConstructable(),ship) ||
                Locked(r,"main",Point(block.LocalPosition))) continue;
            if (block is CommonPropulsionBlock drive && drive.Propulsion!=null && drive is not DriveWheel)
            {
                var f=drive.LocalInHullPropulsionActualForwards;
                // Preserve nonzero stabilization roles. Only propose unmapped translation axes.
                var m=drive.Propulsion;
                if (m.UpScale.Us!=0 || m.RollScale.Us!=0 || m.PitchScale.Us!=0 || m.YawScale.Us!=0 ||
                    m.RightScale.Us!=0 || m.ForwardScale.Us!=0 || m.MainScale.Us!=0) continue;
                string? axis=Math.Abs(f.y)>.90 && profile is "hovercraft" or "submarine" or "surface_ship" or "hydrofoil" ? "upScale":
                    Math.Abs(f.x)>.90 && profile is "hovercraft" or "submarine"?"rightScale":null;
                if (axis!=null) AddDriveChange(drive,new() { ["autoControl"]="Off",
                    [axis]=ScaleText(Math.Sign(axis=="upScale"?f.y:f.x)) },ops,warnings);
            }
            else if (NativeEditor.Surface(block)!=null && r.Tuning!.SurfaceScale is double gain)
                AddDriveChange(block,new() { ["powerScale"]=ScaleText(gain) },ops,warnings);
        }
    }
}
