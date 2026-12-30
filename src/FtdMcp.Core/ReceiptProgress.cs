using System.Diagnostics;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace FtdMcp.Core;

public sealed partial class Reply
{
    public ReceiptMetrics? Journal { get; set; }
}

public sealed class ReceiptMetrics
{
    public long Writes { get; set; }
    public long DeltaWrites { get; set; }
    public long CoalescedUpdates { get; set; }
    public long Bytes { get; set; }
    public double TotalWriteMs { get; set; }
    public double MaxWriteMs { get; set; }
    public int PendingOperations { get; set; }
    public int WriteFailures { get; set; }
}

public sealed partial class ReceiptStore
{
    private long writes, deltas, coalesced, bytes, elapsedTicks, longestTicks;
    private readonly Dictionary<string,DateTime> recoveryIds=new(StringComparer.Ordinal);
    private bool indexed;

    private static bool HasRecovery(EditReceipt receipt) =>
        receipt.Recoveries>0 || receipt.Steps.Any(s=>s.Recovery!=null);

    // Publish the discovery marker first. It is only a hint to look up the
    // canonical receipt, never evidence by itself that a correction succeeded.
    private void MarkRecovery(string path,EditReceipt receipt)
    {
        if (!HasRecovery(receipt)) return;
        string marker=path+".recovery";
        if (!File.Exists(marker)) Publish(marker,System.Text.Encoding.UTF8.GetBytes(receipt.OperationId),true);
        else File.SetLastWriteTimeUtc(marker,DateTime.UtcNow);
    }

    public ReceiptMetrics Metrics
    {
        get
        {
            lock(gate)
            {
                return new ReceiptMetrics { Writes=writes, DeltaWrites=deltas, Bytes=bytes, CoalescedUpdates=coalesced,
                    TotalWriteMs=elapsedTicks*1000d/Stopwatch.Frequency, MaxWriteMs=longestTicks*1000d/Stopwatch.Frequency,
                    PendingOperations=progress.Count, WriteFailures=failures.Count };
            }
        }
    }

    private void RecordWrite(long start,int length,bool delta)
    {
        var ticks=Stopwatch.GetTimestamp()-start;
        lock(gate)
        {
            writes++;
            if (delta) deltas++;
            elapsedTicks+=ticks;
            longestTicks=Math.Max(longestTicks,ticks);
            bytes+=length;
        }
    }

    private void RememberRecovery(EditReceipt receipt)
    {
        if (!HasRecovery(receipt)) return;
        RememberId(receipt.OperationId,DateTime.UtcNow);
    }

    private void RememberId(string id,DateTime observed)
    {
        recoveryIds[id]=observed;
        while (recoveryIds.Count>Math.Max(1,HistoryLimit))
            recoveryIds.Remove(recoveryIds.OrderBy(x=>x.Value).First().Key);
    }

    // Load only on first reconnect. Subsequent polls never rediscover the directory.
    public string[] RecentRecoveryIds(int limit)
    {
        lock(gate)
        {
            if (!indexed)
            {
                if (directory!=null)
                {
                    foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.json.recovery")
                        .OrderByDescending(x=>x.LastWriteTimeUtc).Take(Math.Max(1,HistoryLimit)))
                    {
                        try
                        {
                            if (file.Length>512) continue;
                            var id=File.ReadAllText(file.FullName);
                            if (PathFor(id)+".recovery"==file.FullName && !owned.ContainsKey(id))
                                RememberId(id,file.LastWriteTimeUtc);
                        }
                        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
                    }
                }
                indexed=true;
            }
            return recoveryIds.OrderByDescending(x=>x.Value).Take(limit).Select(x=>x.Key).ToArray();
        }
    }

    [DataContract]
    private sealed class Delta
    {
        [DataMember] public string Id="";
        [DataMember] public int[] Index=Array.Empty<int>();
        [DataMember] public EditStep[] Steps=Array.Empty<EditStep>();
    }

    // A durable reservation always precedes a first full checkpoint. Progress
    // only appends changed step results. The final atomic snapshot supersedes
    // every delta. Partial writes cannot cause an operation to be dispatched.
    private void WriteChanges(string path,EditReceipt previous,EditReceipt current)
    {
        if (current.Steps.Length!=previous.Steps.Length)
            throw new InvalidDataException("The step count of a reviewed operation changed.");
        var index=new List<int>();
        for (int i=0;i<current.Steps.Length;i++)
        {
            var a=previous.Steps[i];
            var b=current.Steps[i];
            if (a.Key!=b.Key) throw new InvalidDataException("A reviewed step changed identity.");
            if (!a.SameProgress(b)) index.Add(i);
        }
        if (index.Count==0) return;
        using var stream=new FileStream(path+".steps",FileMode.Append,FileAccess.Write,FileShare.Read);
        var codec=new DataContractJsonSerializer(typeof(Delta));
        int length=0;
        long start=Stopwatch.GetTimestamp();
        for (int i=0;i<index.Count;i+=128)
        {
            var positions=index.GetRange(i,Math.Min(128,index.Count-i)).ToArray();
            using var frame=new MemoryStream();
            codec.WriteObject(frame,new Delta { Id=current.OperationId,Index=positions,
                Steps=positions.Select(x=>current.Steps[x]).ToArray() });
            int count=checked((int)frame.Length);
            if (count>MaxFrame) throw new IOException("Unusually large receipt update.");
            stream.Write(BitConverter.GetBytes(count),0,4);
            frame.WriteTo(stream);
            length+=count+4;
        }
        stream.Flush(true);
        RecordWrite(start,length,true);
    }

    private const int MaxFrame=8*1024*1024;

    private static void ReadChanges(string path,EditReceipt target)
    {
        string log=path+".steps";
        if (!File.Exists(log)) return;
        using var stream=new FileStream(log,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new BinaryReader(stream);
        var codec=new DataContractJsonSerializer(typeof(Delta));
        while (stream.Length-stream.Position>=4)
        {
            int count=reader.ReadInt32();
            if (count<=0 || count>MaxFrame) throw new InvalidDataException("Invalid receipt update length.");
            if (stream.Length-stream.Position<count) break; // Interrupted final frame.
            using var frame=new MemoryStream(reader.ReadBytes(count),false);
            var delta=(Delta?)codec.ReadObject(frame);
            if (delta?.Id!=target.OperationId || delta?.Index==null || delta.Steps==null ||
                delta.Index.Length!=delta.Steps.Length || delta.Index.Length>128)
                throw new InvalidDataException("Mismatched receipt update.");
            for (int i=0;i<delta.Index.Length;i++)
            {
                int pos=delta.Index[i];
                if (pos<0 || pos>=target.Steps.Length || delta.Steps[i]==null || delta.Steps[i].Key!=target.Steps[pos].Key)
                    throw new InvalidDataException("Mismatched step in receipt update.");
                target.Steps[pos]=delta.Steps[i];
            }
        }
    }
}
