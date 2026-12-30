using System.Globalization;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private static double Efficiency(BlockWithPropulsion unit)=>unit switch
    {
        Propeller=>PropulsionConstants.PropellerThrustPerPower,
        DriveWheel=>PropulsionConstants.WheelThrustPerPower,
        Jet=>PropulsionConstants.JetThrustPerPower,
        IonThruster=>PropulsionConstants.IonThrustPerPower,
        _=>0
    };
    // FtD initializes newly placed powered propellers at MaxPowerScale. The engine's
    // nonlinear curve matters even when manually assigned power scale is negative.
    private static double PropellerDraw(double thrust,double scale) =>
        thrust*PropulsionConstants.PowerUseFactor((float)scale)/PropulsionConstants.PropellerThrustPerPower;

    // Run the same replacement accounting at preview, dispatch and forecast. A drive
    // already at this anchor releases its draw exactly once before sizing the new one.
    internal static double DefaultPropellerScale(MainConstruct ship,BrilliantSkies.Core.Types.Vector3i position,
        int diameter,double reserve) =>
        new DriveBudget(ship).AutomaticScale(("main",position.x,position.y,position.z),diameter,reserve);

    private sealed class DriveBudget
    {
        private readonly Dictionary<(string,int,int,int),(double thrust,double scale)> planned=new();
        public double Existing, OtherLoad, Capacity, FuelAccess, FuelPerSecond, CurrentDemand;
        public double Planned { get; private set; }
        public double Balance=>Capacity-OtherLoad-Planned;

        public DriveBudget(MainConstruct ship)
        {
            var energy=ship.PowerUsageCreationAndFuel;
            Capacity=energy.MaxPower;
            foreach (var consumer in energy.Users)
            {
                CurrentDemand+=consumer.IdealPower;
                if (consumer.User is not BlockWithPropulsion powered || Efficiency(powered)<=0)
                    OtherLoad+=consumer.IdealPower;
            }
            FuelAccess=ship.StorageRestricted.Fuel.CheckQuantity();
            FuelPerSecond=energy.Creators.Where(c=>c.Type.ToString()=="Fuel").Sum(c=>Math.Max(0d,c.MaxFuelUse));
            var store=ship.iBlockTypeStorage.PropulsionStore;
            for(int i=0;i<store.Count;i++)
            {
                if (store.GetBlockAsBlock(i) is not BlockWithPropulsion prop || prop.Propulsion?.PowerScale==null || !prop.IsAlive || Efficiency(prop)<=0) continue;
                var pos=prop.LocalPosition;
                string grid=GridId((AllConstruct)prop.GetConstructableOrSubConstructable());
                planned[(grid,pos.x,pos.y,pos.z)]=(prop.MaxThrust*PropulsionConstants.PropellerThrustPerPower/Efficiency(prop),prop.Propulsion.PowerScale.Us);
            }
            Existing=Planned=planned.Values.Sum(p=>PropellerDraw(p.thrust,p.scale));
        }

        private double Peak((string,int,int,int) key) =>
            planned.TryGetValue(key,out var p)?PropellerDraw(p.thrust,p.scale):0;

        public double AutomaticScale((string,int,int,int) key,int diameter,double reserve)
        {
            double available=Balance+Peak(key)-Capacity*reserve/100;
            return VehicleProfiles.ScaleForBudget(Math.Max(0,available),PropulsionConstants.MaxPowerScale,
                scale=>PropellerDraw(PropulsionConstants.BasePropellerForce*diameter*diameter,scale));
        }

        public void Edit(EditOp op,int diameter,double reserve)
        {
            if (diameter==0 && op.Action is not ("remove" or "replace") &&
                !(op.Action=="configure" && op.Settings?.ContainsKey("powerScale")==true)) return;
            var pos=op.Cell;
            var key=(string.IsNullOrEmpty(op.Grid) ? "main" : op.Grid!,pos[0],pos[1],pos[2]);
            double before=Peak(key);
            double initial=PropulsionConstants.MaxPowerScale;
            if (diameter>0 && op.IsMainGrid() && !(op.Settings?.Count>0))
            {
                initial=AutomaticScale(key,diameter,reserve);
                // Native preflight refuses this placement and retains the old drive.
                if (initial<=0) { Unfunded++; return; }
            }
            if (op.Action is "remove" or "replace") planned.Remove(key);
            if (diameter>0)
                planned[key]=(PropulsionConstants.BasePropellerForce*diameter*diameter,initial);
            if (op.Action is "configure" or "place" or "replace" && op.Settings!=null && op.Settings.TryGetValue("powerScale",out string value) &&
                planned.TryGetValue(key,out var drive))
            {
                if (!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var scale) ||
                    float.IsNaN(scale) || Math.Abs(scale)>PropulsionConstants.MaxPowerScale)
                    throw new ArgumentException("Use a propeller power scale within the installed game limits.");
                planned[key]=(drive.thrust,scale);
            }
            Planned=Math.Max(0,Planned+Peak(key)-before);
        }

        public int Unfunded { get; private set; }

        public object Report() => new
        {
            EngineCapacity=Round(Capacity), CurrentDemand=Round(CurrentDemand), UnfundedPropellers=Unfunded,
            CurrentUnserved=Round(Math.Max(0,CurrentDemand-Capacity)),
            ExistingPropellerPeak=Round(Existing), ProjectedPropellerPeak=Round(Planned),
            OtherDemandAtSample=Round(OtherLoad), ProjectedDemand=Round(OtherLoad+Planned),
            ProjectedReserve=Round(Balance), Shortfall=Round(Math.Max(0,-Balance)),
            ReservePercent=Capacity>0 ? (double?)Round(Balance*100/Capacity) : null,
            FullRpmFuelDemandPerSecond=Round(FuelPerSecond),
            SecondsOfAccessibleFuelAtFullRpm=FuelPerSecond>0 ? (double?)Round(FuelAccess/FuelPerSecond) : null,
            Assumptions="Existing powered propellers, jets and wheels with known draw at simultaneous maximum. New placements include standard boat propellers. Other loads at sampled demand, with peak unknown. Fuel assumes no replenishment. Verify under load."
        };
    }
}
