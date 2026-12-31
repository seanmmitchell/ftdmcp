using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace FtdMcp.Core;

/// <summary>One durable claim per operation. Only the claimant may update its receipt.</summary>
public sealed partial class ReceiptStore
{
    [DataContract]
    private sealed class Entry
    {
        [DataMember(IsRequired = true)] public string Fingerprint = "";
        [DataMember(IsRequired = true)] public EditReceipt Receipt = null!;
    }

    private readonly object gate = new();
    private readonly string? directory;
    // Encoded snapshots keep the caller's mutable in-flight steps out of previously saved results.
    private readonly Dictionary<string, (string fingerprint, byte[] snapshot)> owned = new(StringComparer.Ordinal);
    private readonly Dictionary<string,EditReceipt> progress = new(StringComparer.Ordinal);
    private readonly Dictionary<string,EditReceipt> checkpoints = new(StringComparer.Ordinal);
    private readonly Queue<string> pending = new();
    private readonly HashSet<string> queued = new(StringComparer.Ordinal);
    private readonly Dictionary<string,Exception> failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string,DateTime> updated = new(StringComparer.Ordinal);
    private readonly Queue<string> completed = new();
    private readonly HashSet<string> terminal = new(StringComparer.Ordinal);
    private string? writing;
    private bool running;
    public int HistoryLimit { get; set; } = 128;

    public ReceiptStore(string? directory)
    {
        if (directory != null) this.directory = Directory.CreateDirectory(directory).FullName;
    }

    private string? PathFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
            throw new ArgumentException("Use an operation ID of 1–128 characters.");
        if (directory == null) return null;
        // IDs are opaque and case-sensitive, even on Windows. Never interpret one as a path.
        using var hash = SHA256.Create();
        var digest = hash.ComputeHash(new UTF8Encoding(false, true).GetBytes(id));
        return Path.Combine(directory, BitConverter.ToString(digest).Replace("-", "") + ".json");
    }

    public bool TryBegin(string id, string fingerprint, out EditReceipt? existing)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) throw new ArgumentException("Missing operation fingerprint.");
        string? path = PathFor(id);
        lock (gate)
        {
            var entry = Lookup(id, path);
            if (entry == null)
            {
                // An abrupt stop between a native submission and Save must never permit a second dispatch.
                var snapshot = Encode(fingerprint, new EditReceipt { OperationId = id, Status = "unknown" });
                if (path == null || Publish(path, snapshot, create: true))
                {
                    owned.Add(id, (fingerprint, snapshot));
                    updated[id]=DateTime.UtcNow;
                    existing = null;
                    return true;
                }
                // A second process won the atomic create.
                entry = Lookup(id, path) ?? throw new IOException("Operation claim could not be verified.");
            }
            if (!string.Equals(fingerprint, entry.Fingerprint, StringComparison.Ordinal))
                throw new ArgumentException("This operation ID already belongs to a different request.");
            existing = entry.Receipt;
            return false;
        }
    }

    public void Save(EditReceipt receipt)
    {
        string id = receipt.OperationId;
        string? path = PathFor(id);
        lock (gate)
        {
            if (!owned.TryGetValue(id, out var claim))
                throw new ArgumentException("This session has no claim for the operation ID.");
            // Never race an older progress write with publication of the terminal result.
            while (writing==id) Monitor.Wait(gate);
            progress.Remove(id);
            byte[] snapshot = Encode(claim.fingerprint, receipt);
            if (path != null)
            {
                MarkRecovery(path,receipt);
                Publish(path, snapshot, create: false);
            }
            if (checkpoints.Remove(id) && path!=null)
            {
                // The terminal receipt wins even if deletion of progress data fails.
                try { File.Delete(path+".steps"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            owned[id] = (claim.fingerprint, snapshot);
            failures.Remove(id);
            updated[id]=DateTime.UtcNow;
            RememberRecovery(receipt);
            if (path!=null && !Unfinished(receipt.Status) && terminal.Add(id))
            {
                completed.Enqueue(id);
                while (completed.Count>Math.Max(1,HistoryLimit))
                {
                    var retired=completed.Dequeue();
                    terminal.Remove(retired);
                    owned.Remove(retired);
                    updated.Remove(retired);
                    // Keep the durable file as the idempotency record.
                }
            }
        }
    }

    // The caller transfers ownership of a detached cumulative snapshot. Only the
    // newest unsaved snapshot per operation is needed, including all prior events.
    public void SaveProgress(EditReceipt detached)
    {
        if (directory==null || !Unfinished(detached.Status)) { Save(detached); return; }
        string id=detached.OperationId;
        lock(gate)
        {
            if (!owned.ContainsKey(id) || terminal.Contains(id))
                throw new ArgumentException("This session has no active claim for that operation.");
            if (failures.TryGetValue(id,out var failure))
                throw new IOException("Progress persistence failed. Reconcile this operation before continuing.",failure);
            if (progress.Count>=128 && !progress.ContainsKey(id))
                throw new IOException("Receipt queue is full. Pause new work and check storage.");
            if (queued.Contains(id)) coalesced++;
            progress[id]=detached;
            updated[id]=DateTime.UtcNow;
            RememberRecovery(detached);
            if (queued.Add(id)) pending.Enqueue(id);
            if (running) return;
            running=true;
            ThreadPool.QueueUserWorkItem(_=>Drain());
        }
    }

    private void Drain()
    {
        while (true)
        {
            string id, fingerprint;
            EditReceipt snapshot;
            EditReceipt? previous;
            lock(gate)
            {
                if (pending.Count==0) { running=false; Monitor.PulseAll(gate); return; }
                id=pending.Dequeue();
                queued.Remove(id);
                if (!progress.TryGetValue(id,out snapshot!)) continue;
                fingerprint=owned[id].fingerprint;
                checkpoints.TryGetValue(id,out previous);
                writing=id;
            }
            Exception? failed=null;
            try
            {
                var path=PathFor(id)!;
                if (previous==null || snapshot.Recoveries!=previous.Recoveries) MarkRecovery(path,snapshot);
                if (previous==null)
                    Publish(path,Encode(fingerprint,snapshot),create:false);
                else WriteChanges(path,previous,snapshot);
            }
            catch (Exception ex) { failed=ex; }
            lock(gate)
            {
                if (failed!=null) failures[id]=failed;
                else checkpoints[id]=snapshot;
                if (ReferenceEquals(progress[id],snapshot)) progress.Remove(id);
                writing=null;
                Monitor.PulseAll(gate);
            }
        }
    }

    public void Flush()
    {
        lock(gate)
        {
            while (running) Monitor.Wait(gate);
            if (failures.Count>0) throw new IOException("Incomplete progress write.",failures.Values.First());
        }
    }

    // Reconnect discovery only. Order paths by file time before decoding the
    // bounded set of recent receipts. Never infer an ID from the file name.
    public string[] RecentIds(int limit)
    {
        if (limit<=0) return Array.Empty<string>();
        Dictionary<string,DateTime> times;
        lock(gate) times=new Dictionary<string,DateTime>(updated,StringComparer.Ordinal);
        if (directory!=null)
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.json")
                .OrderByDescending(x=>x.LastWriteTimeUtc).Take(limit))
            {
                try
                {
                    using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                    var entry=(Entry?)new DataContractJsonSerializer(typeof(Entry)).ReadObject(stream);
                    string? id=entry?.Receipt?.OperationId;
                    if (id!=null && !times.ContainsKey(id) && PathFor(id)==file.FullName)
                        times[id]=file.LastWriteTimeUtc;
                }
                catch (Exception ex) when (ex is IOException or SerializationException or ArgumentException or
                    UnauthorizedAccessException or System.Xml.XmlException) { /* Never adopt an unreadable receipt. */ }
            }
        }
        return times.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key,StringComparer.Ordinal)
            .Take(limit).Select(x=>x.Key).ToArray();
    }

    public EditReceipt? Find(string id)
    {
        string? path = PathFor(id);
        lock (gate) return Lookup(id, path)?.Receipt;
    }

    private Entry? Lookup(string id, string? path)
    {
        if (owned.TryGetValue(id, out var claim))
        {
            var bytes=progress.TryGetValue(id,out var current) || checkpoints.TryGetValue(id,out current) ?
                Encode(claim.fingerprint,current) : claim.snapshot;
            using var stream = new MemoryStream(bytes, false);
            return Decode(stream, id);
        }
        if (path == null) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var entry = Decode(stream, id);
            // A different session cannot tell how far an interrupted native command progressed.
            // Keep verified steps for reconciliation. Never restart its queue from disk.
            var receipt = entry.Receipt;
            if (Unfinished(receipt.Status))
            {
                ReadChanges(path,receipt);
                receipt.Status = "unknown";
            }
            foreach (var step in receipt.Steps)
            {
                if (!Unfinished(step.Status)) continue;
                step.Status = "unknown";
                step.Message = "Recorded by an earlier session. Inspect the ship before making another change.";
                step.Reversible = false;
            }
            receipt.Counts=receipt.Steps.GroupBy(s=>s.Status).ToDictionary(g=>g.Key,g=>g.Count());
            receipt.Recoveries=receipt.Steps.Count(s=>s.Recovery!=null);
            return entry;
        }
        catch (FileNotFoundException) { return null; }
    }

    private static bool Unfinished(string status) =>
        status is "pending" or "waiting_materials" or "queued" or "ready" or "submitted" or "checking" or "preparing";

    private static byte[] Encode(string fingerprint, EditReceipt receipt)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(Entry)).WriteObject(stream,
            new Entry { Fingerprint = fingerprint, Receipt = receipt });
        return stream.ToArray();
    }

    private static Entry Decode(Stream stream, string id)
    {
        try
        {
            var entry = (Entry?)new DataContractJsonSerializer(typeof(Entry)).ReadObject(stream);
            if (entry?.Receipt?.OperationId != id || string.IsNullOrWhiteSpace(entry.Fingerprint) ||
                entry.Receipt.Steps == null || entry.Receipt.Steps.Any(step => step == null))
                throw new InvalidDataException("The saved receipt does not match this operation.");
            return entry;
        }
        catch (SerializationException ex) { throw new InvalidDataException("Unreadable receipt. Dispatch blocked.", ex); }
    }

    private bool Publish(string path, byte[] bytes, bool create)
    {
        var start=System.Diagnostics.Stopwatch.GetTimestamp();
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            if (create)
            {
                // Unix File.Move can check for absence and then rename over a competing
                // claim. Serialize just publication across stores and processes.
                using var claim = new Mutex(false, "FtdMcp.Receipt." + Path.GetFileName(path));
                try { claim.WaitOne(); }
                catch (AbandonedMutexException) { /* The new owner must check the file. */ }
                try
                {
                    if (File.Exists(path)) return false;
                    File.Move(temp, path);
                }
                finally { claim.ReleaseMutex(); }
            }
            else File.Replace(temp, path, null);
            RecordWrite(start,bytes.Length,false);
            return true;
        }
        catch (IOException) when (create && File.Exists(path)) { return false; }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
