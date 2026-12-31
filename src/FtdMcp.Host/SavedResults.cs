using System.Text.Json;
using System.Text.Json.Nodes;
using FtdMcp.Core;

namespace FtdMcp.Host;

// Holds complete lists that did not fit in a reply. The mod's selections hold live blocks.
// These hold proposed steps or report rows, so the companion can page or preview them by ID.
public sealed class SavedResults(Func<long>? clock=null)
{
    public sealed record Entry(string Id,string? ShipId,string Source,string Path,long Expires,JsonElement[] Rows,long Bytes)
    {
        public bool IsPlan => Id.StartsWith(PlanPrefix,StringComparison.Ordinal);
        public string Kind => IsPlan?"plan":"rows";
    }

    public const int Lifetime=5*60*1000,MaxEntries=24;
    public const long MaxBytes=8*1048576;
    private const string PlanPrefix="plan_",RowPrefix="rows_";
    public static readonly SavedResults Current=new();

    private readonly object gate=new();
    private readonly List<Entry> entries=new();
    private long Now => clock?.Invoke()??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static bool Owns(string? id) => id!=null &&
        (id.StartsWith(PlanPrefix,StringComparison.Ordinal) || id.StartsWith(RowPrefix,StringComparison.Ordinal));

    public Entry Save(string? shipId,string source,string path,bool plan,JsonArray rows)
    {
        // Detach from the reply. Raw JSON keeps numbers and optional fields exactly as sent.
        var json=rows.ToJsonString();
        using var document=JsonDocument.Parse(json);
        var entry=new Entry((plan?PlanPrefix:RowPrefix)+Guid.NewGuid().ToString("N"),shipId,source,path,Now+Lifetime,
            document.RootElement.EnumerateArray().Select(r=>r.Clone()).ToArray(),json.Length);
        lock (gate)
        {
            Expire();
            while (entries.Count>=MaxEntries || entries.Count>0 && entries.Sum(e=>e.Bytes)+entry.Bytes>MaxBytes)
                entries.RemoveAt(0);
            entries.Add(entry);
        }
        return entry;
    }

    public Entry? Find(string? shipId,string? id)
    {
        lock (gate)
        {
            Expire();
            return entries.Find(e=>e.Id==id && (e.ShipId==null || e.ShipId==shipId));
        }
    }

    public bool Release(string? shipId,string? id)
    {
        lock (gate) return Find(shipId,id) is { } entry && entries.Remove(entry);
    }

    private void Expire()
    {
        long now=Now;
        entries.RemoveAll(e=>e.Expires<=now);
    }

    public static Reply Missing() => Reply.Fail(
        "Saved list unavailable for this ship. Repeat the original request after expiry, release or a companion restart. Newer lists can also replace it.");

    public static Reply Unsupported() => Reply.Fail(
        "This ID holds a saved plan or report, not live blocks. Page it with inspect_selection or pass a plan ID as preview_edit.selectionId.");

    public static SelectionInfo Describe(Entry entry) => new() { SelectionId=entry.Id,ShipId=entry.ShipId??"",
        Kind=entry.Kind,Source=entry.Source,ExpiresAtUnixMs=entry.Expires,Count=entry.Rows.Length };

    public Reply Page(string shipId,string id,int offset,int? sample,string? detail,string? viewRevision)
    {
        if (detail is not (null or "auto" or "full") || viewRevision!=null)
            return Reply.Fail("Saved lists support detail=full with offset, or a sample.");
        if (offset<0 || sample is <1 or >16 || sample!=null && offset!=0)
            return Reply.Fail("Use a nonnegative offset, or sample=1..16 without offset.");
        if (Find(shipId,id) is not { } entry) return Missing();
        if (offset>0 && offset>=entry.Rows.Length) return Reply.Fail("Offset exceeds the saved list.");
        var rows=entry.Rows.Skip(offset).Take(sample??96).ToArray();
        int next=offset+rows.Length;
        return new Reply { Ok=true,Protocol=LiveEdits.Protocol,
            Message=entry.IsPlan?"Saved plan. Preview all of it with preview_edit.selectionId. Nothing has been placed.":
                "Saved rows from "+entry.Source+". They are not refreshed.",
            NextOffset=next<entry.Rows.Length?next:null, Selection=Describe(entry),
            Display=new ResultView { DetailUsed="full",ReadTool="inspect_selection",Total=entry.Rows.Length,Returned=rows.Length },
            DataJson=JsonSerializer.Serialize(new { entry.Path,Offset=offset,Members=rows }) };
    }
}
