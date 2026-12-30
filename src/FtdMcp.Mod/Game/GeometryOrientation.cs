using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    private static Vector3 AxisVector(int axis)
    {
        int sign=Math.Sign(axis);
        return Math.Abs(axis) switch
        {
            1=>new Vector3(sign,0,0), 2=>new Vector3(0,sign,0), 3=>new Vector3(0,0,sign),
            _=>throw new ArgumentException("Invalid face.")
        };
    }

    // The visual front of ERA is +Z. A transmitter's plug is -Y. Resolve that distinction
    // before native attachment checks so the exact same orientation drives placement and preview.
    internal static int SemanticRotation(EditOp op,ItemDefinition item,AllConstruct grid,
        Func<Vector3i,bool>? overlaySupport=null)
    {
        if(op.Orientation==null && op.AttachTo==null) return Rotation(op);
        if(op.Rotation.HasValue || !string.Equals(op.Facing,"forward",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use orientation or rotation/facing, not both.");
        var cell=VesselPlans.Cell(op.Cell);
        string mode=(op.Orientation??"connector").Trim().ToLowerInvariant();
        int local=3,target;
        if(mode=="connector" || mode=="outward")
        {
            bool Live(int[] p,bool auto)
            {
                if(!auto && overlaySupport!=null) return overlaySupport(new Vector3i(p[0],p[1],p[2]));
                var b=grid.AllBasicsRestricted.GetBlockViaLocalPosition(p[0],p[1],p[2]);
                return b!=null && !b.IsDeleted && b.IsAlive &&
                    (!auto || item.Code?.ClassName!="EraArmour" || b.item.ComponentId.Guid!=item.ComponentId.Guid);
            }
            int support;
            if(op.AttachTo!=null)
            {
                support=GeometryFace.Adjacent(cell,op.AttachTo);
                if(!Live(op.AttachTo,false)) throw new ArgumentException("attachTo requires a live neighbour on the same grid.");
            }
            else
            {
                var supports=new List<int>();
                foreach(var d in Directions)
                {
                    var q=new[]{cell[0]+d.x,cell[1]+d.y,cell[2]+d.z};
                    if(Live(q,true)) supports.Add(GeometryFace.Adjacent(cell,q));
                }
                support=GeometryFace.Backing(supports);
            }
            if(mode=="connector")
            {
                var a=item.AttachDirections;
                var attached=new[]{a.Left ? -1:0,a.Right ? 1:0,a.Down ? -2:0,a.Up ? 2:0,
                    a.Back ? -3:0,a.Forwards ? 3:0}.Where(f=>f!=0).ToArray();
                if(attached.Length!=1)
                    throw new ArgumentException("Connector orientation needs exactly one local attachment face. Specify the functional direction instead.");
                local=attached[0]; target=support;
            }
            else target=-support;
        }
        else
        {
            if(op.AttachTo!=null) throw new ArgumentException("Use attachTo only for connector or outward.");
            target=GeometryFace.Axis(mode);
        }
        var axis=AxisVector(local);
        var wanted=AxisVector(target);
        for(int rot=0;rot<24;rot++)
        {
            if(Vector3.Dot(Quats.IndexToQuaternion(rot)*axis,wanted)<.999f) continue;
            if(StoredRotation(item,rot)!=rot)
                throw new ArgumentException("FtD fixes this block's orientation. Choose a compatible direction.");
            return rot;
        }
        throw new ArgumentException("No native orientation matches the requested face.");
    }
}
