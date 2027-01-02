using BrilliantSkies.Core.Serialisation.Bytes;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.DataManagement.DataOwnerInterfaces;
using BrilliantSkies.DataManagement.Serialisation;
using FtdMcp.Core;

namespace FtdMcp.Mod;

// CSave writes each individual SaveRented record with the blueprint's three-byte
// index as its prefix. Use the same FtD serializer and loader on a detached
// conversion. Never temporarily change the running vehicle for an export.
internal static class VehicleExport
{
    public static byte[] Capture(Block block)
    {
        using var rented=((ISaveableDataOwner)block).SaveRented();
        return rented.AnythingWritten?rented.SerialiseToNewArray(0,3):Array.Empty<byte>();
    }

    private static IEnumerable<Blueprint> Parts(Blueprint part)
    {
        yield return part;
        if (part.SCs!=null)
            foreach(var child in part.SCs)
                foreach(var nested in Parts(child)) yield return nested;
    }

    private static byte[] At(byte[] snapshot,int index)
    {
        if (snapshot.Length==0) return Array.Empty<byte>();
        var copy=(byte[])snapshot.Clone();
        ByteConversion.ConvertInAnUnsignedInt(copy,0,3,(ulong)index);
        return copy;
    }

    public static DrivePolicy.Entry[] Prepare(MainConstruct main,Blueprint bp,DrivePolicy? state,Request? request)
    {
        if (state?.Pending!=null) throw new ArgumentException("Wait for current drive settings to verify before saving.");
        if (state==null && !string.IsNullOrEmpty(request?.TuningRevision))
            throw new ArgumentException("The reviewed tuning plan is unavailable. Inspect the ship again.");
        state?.ReconcileRestored(main);
        var retiring=state?.ReviewMissing(main,request)??Array.Empty<DrivePolicy.Entry>();
        bool promote=request?.PromoteTuning==true;
        if (promote && (state==null || string.IsNullOrEmpty(request!.TuningRevision) ||
            request.TuningRevision!=state.View.Revision || state.View.Compensating==0))
            throw new ArgumentException("Read TuningState and explicitly confirm its current compensating revision.");
        if (state==null) return retiring;
        var remaining=state.Drives.Except(retiring).ToArray();
        if (state.Uncertain && remaining.Any(d=>!ReferenceEquals(DrivePolicy.Find(main,d.Target),d.Block) ||
            !Capture(d.Block).SequenceEqual(d.Last)))
            throw new ArgumentException("An unverified drive differs from the last confirmed state. Reconcile it before saving.");
        foreach(var group in remaining.Where(d=>d.Changed).GroupBy(d=>d.Target.Grid))
        {
            // Docked drones follow the ship's own grids, and their grids are numbered from 1 again.
            var grid=group.Key=="main"?bp:Parts(bp).Skip(1).FirstOrDefault(p=>p.PersistentSubObjectIndex.ToString()==group.Key);
            if (grid==null) throw new ArgumentException("Cannot match adaptive child grid. No blueprint published.");
            var replace=new Dictionary<int,DrivePolicy.Entry>();
            var rotations=grid.GetBLRAsQuaternions();
            foreach(var d in group)
            {
                var p=d.Target.Cell;
                if (!ReferenceEquals(DrivePolicy.Find(main,d.Target),d.Block) || !Capture(d.Block).SequenceEqual(d.Last))
                    throw new ArgumentException("A compensated drive changed. Review it before saving. No live settings were touched.");
                int index=Array.FindIndex(grid.BLP,v=>v.x==p[0] && v.y==p[1] && v.z==p[2]);
                if (index<0 || grid.BlockIds[index]!=d.Block.itemNumber ||
                    Quats.QuaternionToIndex(rotations[index])!=Quats.QuaternionToIndex(d.Block.LocalRotation))
                    throw new ArgumentException("Drive identity or orientation could not be matched in the converted blueprint.");
                replace.Add(index,d);
            }
            using var stream=new MemoryStream();
            var data=grid.BlockData??Array.Empty<byte>();
            uint offset=0;
            while (offset<data.Length)
            {
                uint start=offset;
                using var reader=SuperLoader.Rent();
                int index=checked((int)reader.Deserialise(data,ref offset,3));
                if (offset<=start || offset>data.Length || index<0 || index>=grid.BLP.Length)
                    throw new ArgumentException("Unsupported blueprint block encoding.");
                if (replace.TryGetValue(index,out var d))
                {
                    if (!At(d.Last,index).SequenceEqual(data.Skip((int)start).Take((int)(offset-start))))
                        throw new ArgumentException("Live and detached drive records differ. No file published.");
                    var record=At(promote?d.Last:d.Baseline,index);
                    stream.Write(record,0,record.Length);
                    replace.Remove(index);
                }
                else stream.Write(data,(int)start,(int)(offset-start));
            }
            foreach (var pair in replace)
            {
                if (pair.Value.Last.Length!=0) throw new ArgumentException("Detached drive record missing.");
                if (!promote)
                {
                    var record=At(pair.Value.Baseline,pair.Key);
                    stream.Write(record,0,record.Length);
                }
            }
            grid.BlockData=stream.ToArray();
        }
        return retiring;
    }

    public static bool Same(Blueprint source,Blueprint? saved)
    {
        if (saved==null) return false;
        var expected=Parts(source).ToArray();
        var actual=Parts(saved).ToArray();
        return expected.Length==actual.Length && expected.Zip(actual,(a,b)=>
            a.PersistentSubObjectIndex==b.PersistentSubObjectIndex && a.BlockIds.SequenceEqual(b.BlockIds) &&
            a.BLP.SequenceEqual(b.BLP) && a.BLR.SequenceEqual(b.BLR) &&
            (a.BlockData??Array.Empty<byte>()).SequenceEqual(b.BlockData??Array.Empty<byte>())).All(x=>x);
    }
}
