using System.Text;
using System.Text.Json.Nodes;

namespace FtdMcp.Host;

// Clients cut long replies at an arbitrary character. Stay under a known size by leaving out
// complete rows or complete lists, and say so at the end. Never shorten a value or a row.
public static class ResponseLimit
{
    private sealed record Rows(string Path,JsonArray List,int[] Sizes);

    // Lists that restart at NextOffset. Lists for one tool share the offset, so they keep the
    // same number of rows. Leave out tools whose Suggested steps describe only the current page
    // (restore_design and connected missile pads). Moving their offset would repeat steps.
    private static readonly Dictionary<string,string[]> Paged=new()
    {
        ["inspect_construct"]=["Ships"], ["list_ships"]=["Ships"], ["list_blueprints"]=["Ships"],
        ["search_blocks"]=["Data.Blocks"], ["find_mounts"]=["Data.Sites"], ["list_assemblies"]=["Data.Names"],
        ["inspect_selection"]=["Data.Members"], ["refine_selection"]=["Data.Members"],
        ["inspect_damage"]=["Data.Entries","Data.Members"], ["inspect_geometry"]=["Data.Components"],
        ["inspect_missiles"]=["Data.Components"], ["combat_telemetry"]=["Data.Samples"],
        ["inspect_ai"]=["Data.Mainframes","Data.Links.Mainframes","Data.Links.Sensors","Data.Links.Controllers"],
        ["inspect_aps"]=["Data.Guns","Data.Shells","Data.Guns.0.Hardware","Data.Guns.0.Intakes","Data.Guns.0.Racks"],
        ["inspect_systems"]=["Data.Children","Data.Weapons","Data.Helms","Data.Ai.Mainframes","Data.Ai.Sensors",
            "Data.Ai.Controllers","Data.Power.Producers","Data.Power.Consumers","Data.Propulsion.Modules","Data.Propulsion.StockRudders"],
        ["preview_edit"]=["Receipt.Steps"], ["apply_edit"]=["Receipt.Steps"], ["verify_edit"]=["Receipt.Steps"],
        ["undo_edit"]=["Receipt.Steps"], ["cancel_preview"]=["Receipt.Steps"]
    };

    private const int SmallList=1024,KeyBytes=64;

    // Returns null when the reply already fits. Otherwise returns a trimmed copy ending in Truncation.
    // Overhead is the size of the summary sent beside the reply in structured content.
    public static JsonObject? Fit(string tool,JsonObject reply,int limit,int overhead,int offset,string? shipId,SavedResults store)
    {
        if (Size(reply)+overhead<=limit) return null;
        int reserve=512;
        while (true)
        {
            var copy=reply.DeepClone().AsObject();
            var saved=new List<(string Path,JsonArray List)>();
            int keep=Trim(tool,copy,limit-overhead-reserve,saved,out var cut);
            // Measure with IDs of the final length before storing anything.
            var draft=Notice(tool,copy,limit,offset,keep,cut,saved.Select(s=>(s.Path,s.List.Count,
                (string?)"plan_00000000000000000000000000000000")).ToList());
            // The notice closes both the reply and the structured summary. Allow for its key,
            // a new NextOffset and the selection details.
            int needed=2*Size(draft)+KeyBytes+(saved.Count>0?512:0);
            if (needed>reserve && Size(copy)+overhead+needed>limit && (keep>1 || HasLists(tool,copy)))
            {
                reserve=needed;
                continue;
            }

            var omitted=new List<(string Path,int Total,string? Id)>();
            foreach (var (path,list) in saved)
            {
                // A page of suggested steps from an existing operation is not a new plan.
                bool plan=path=="Suggested" && !Paged.GetValueOrDefault(tool,[]).Contains("Receipt.Steps");
                var entry=store.Save(shipId??Text(copy["Data"] as JsonObject,"ShipId"),tool,path,plan,list);
                omitted.Add((path,list.Count,entry.Id));
                if (plan && copy["Selection"]==null)
                    copy["Selection"]=JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new {
                        SelectionId=entry.Id,ShipId=entry.ShipId??"",entry.Kind,entry.Source,Count=list.Count,ExpiresAtUnixMs=entry.Expires }));
            }
            if (cut.Count>0)
            {
                copy["NextOffset"]=offset+keep;
                if (copy["Display"] is JsonObject display)
                {
                    display["Returned"]=keep;
                    display["DetailsOmitted"]=true;
                }
            }
            var notice=Notice(tool,copy,limit,offset,keep,cut,omitted);
            if (Size(copy)+overhead+2*Size(notice)+KeyBytes/2>limit)
                notice["Oversize"]="The remaining content exceeds the limit and is sent whole. Narrow the request if your client cuts it.";
            copy["Truncation"]=notice;
            return copy;
        }
    }

    private static int Trim(string tool,JsonObject reply,int room,List<(string,JsonArray)> saved,out List<(string Path,int Returned,int Rows)> cut)
    {
        cut=new();
        var pages=Pages(tool,reply);
        int longest=pages.Count==0?0:pages.Max(p=>p.List.Count);
        int size=Size(reply);
        int Fits()
        {
            int total=size,keep=longest;
            while (keep>1 && total>room)
            {
                keep--;
                foreach (var page in pages)
                    if (keep<page.Sizes.Length) total-=page.Sizes[keep]+1;
            }
            return total<=room?keep:0;
        }

        // Prefer shorter pages. Move a separate list out only when it crowds out most of a page.
        int rows=Fits();
        while (rows==0 && size>room || rows*4<longest)
        {
            var largest=Lists(reply,pages).OrderByDescending(l=>l.Size).FirstOrDefault();
            if (largest.List==null || rows>0 && largest.Size<room/4) break;
            // Absent, never empty. An empty list would claim there was nothing to report.
            ((JsonObject)largest.List.Parent!).Remove(largest.Key);
            saved.Add((largest.Path,largest.List));
            size=Size(reply);
            rows=Fits();
        }
        // Always make progress. A single row over the limit is still sent complete.
        int count=longest==0?0:Math.Max(1,rows);
        foreach (var page in pages)
        {
            int before=page.List.Count;
            if (before<=count) continue;
            while (page.List.Count>count) page.List.RemoveAt(page.List.Count-1);
            cut.Add((page.Path,count,before));
        }
        return count;
    }

    private static List<Rows> Pages(string tool,JsonObject reply)
    {
        var result=new List<Rows>();
        void Add(string path)
        {
            if (Find(reply,path) is JsonArray { Count:>0 } list)
                result.Add(new(path,list,list.Select(Size).ToArray()));
        }
        // Summary rows are examples and have no offset to resume from.
        if (Text(reply["Display"] as JsonObject,"DetailUsed")=="summary") return result;
        if (tool=="inspect_region")
        {
            // Map columns are parallel arrays. Removed anchors follow the changed blocks in the
            // page order, so a delta page can only shorten Blocks after Removed is gone.
            if (Find(reply,"Data.Columns") is JsonObject { Count:>0 } columns)
                foreach (var (key,_) in columns) Add("Data.Columns."+key);
            else if (Find(reply,"Data.Members") is JsonArray) Add("Data.Members");
            else if (Find(reply,"Data.Removed") is not JsonArray { Count:>0 }) Add("Data.Blocks");
            return result;
        }
        foreach (var path in Paged.GetValueOrDefault(tool,[])) Add(path);
        // A draft page carries one suggested step per receipt row. Cut both together.
        if (result is [{ Path:"Receipt.Steps" } steps] && reply["Suggested"] is JsonArray ops && ops.Count==steps.List.Count &&
            ops.Zip(steps.List).All(p=>Text(p.First as JsonObject,"Key")==Text(p.Second as JsonObject,"Key"))) Add("Suggested");
        return result;
    }

    private static bool HasLists(string tool,JsonObject reply) => Lists(reply,Pages(tool,reply)).Any();

    // Only lists of proposals or report rows. Receipts, warnings, approvals and pending IDs always stay.
    private static IEnumerable<(string Path,string Key,JsonArray List,int Size)> Lists(JsonObject reply,List<Rows> pages)
    {
        IEnumerable<(string,string,JsonArray,int)> Walk(JsonObject node,string prefix)
        {
            foreach (var (key,value) in node)
            {
                if (value is JsonObject child)
                    foreach (var item in Walk(child,prefix+key+".")) yield return item;
                if (value is not JsonArray list || pages.Any(p=>ReferenceEquals(p.List,list))) continue;
                // Pages can sit inside this list, such as the feeds of one selected gun.
                if (pages.Any(p=>p.Path.StartsWith(prefix+key+".",StringComparison.Ordinal))) continue;
                int size=Size(list);
                if (size>=SmallList) yield return (prefix+key,key,list,size);
            }
        }
        foreach (var key in new[]{"Suggested","Reports","Ships"})
            if (reply[key] is JsonArray list && !pages.Any(p=>ReferenceEquals(p.List,list)) && Size(list)>=SmallList)
                yield return (key,key,list,Size(list));
        if (reply["Data"] is JsonObject data)
            foreach (var item in Walk(data,"Data.")) yield return item;
    }

    private static JsonObject Notice(string tool,JsonObject reply,int limit,int offset,int keep,
        List<(string Path,int Returned,int Rows)> cut,List<(string Path,int Total,string? Id)> saved)
    {
        var omitted=new JsonArray();
        foreach (var item in saved)
            omitted.Add(new JsonObject { ["Path"]=item.Path,["Returned"]=0,["Total"]=item.Total,["SelectionId"]=item.Id });
        foreach (var item in cut)
            omitted.Add(new JsonObject { ["Path"]=item.Path,["Returned"]=item.Returned,["PageRows"]=item.Rows });
        var notice=new JsonObject { ["Error"]="Response limit reached. Every object shown is complete.",
            ["LimitBytes"]=limit,["Omitted"]=omitted };
        var steps=new List<string>();
        if (cut.Count>0)
        {
            notice["NextOffset"]=offset+keep;
            steps.Add(Resume(tool,reply,offset+keep));
        }
        if (saved.Any(s=>s.Path=="Suggested" && s.Id?.StartsWith("plan_",StringComparison.Ordinal)==true))
            steps.Add("Pass the plan's SelectionId to preview_edit as selectionId, or page it with inspect_selection.");
        if (saved.Any(s=>s.Path!="Suggested" || s.Id?.StartsWith("rows_",StringComparison.Ordinal)==true))
            steps.Add("Read an omitted list with inspect_selection and its SelectionId.");
        if (steps.Count==0) steps.Add("Narrow the request.");
        notice["NextAction"]=string.Join(" ",steps);
        return notice;
    }

    private static string Resume(string tool,JsonObject reply,int next)
    {
        string? mode=Text(reply["Display"] as JsonObject,"DetailUsed");
        string detail=mode==null?"":", detail="+mode;
        if (tool=="undo_edit" && Text(reply["Display"] as JsonObject,"ReadTool")=="undo_edit")
            return $"Repeat undo_edit with previewOnly=true{detail} and offset={next}.";
        if (tool is "preview_edit" or "apply_edit" or "undo_edit" or "cancel_preview" or "verify_edit")
            return $"Call verify_edit with this operation ID{detail} and offset={next}. Do not resubmit the edit.";
        if (tool=="inspect_construct") return $"Call list_ships with offset={next}.";
        if (tool is "refine_selection" || tool is "inspect_region" or "inspect_damage" && Find(reply,"Data.Members")!=null)
            return $"Call inspect_selection with the returned selection ID{detail} and offset={next}.";
        if (tool=="inspect_region" && Find(reply,"Data.Columns")!=null)
            return $"Repeat inspect_region with mode=reopen, this snapshotId, the same fields and offset={next}.";
        if (tool=="inspect_region")
            return $"Repeat the same request with detail=full and offset={next}"+
                (Text(reply["Data"] as JsonObject,"PageToken")==null?".":" and Data.PageToken.");
        return $"Repeat the same request with offset={next}.";
    }

    private static JsonNode? Find(JsonNode? node,string path)
    {
        foreach (var part in path.Split('.'))
            node=node switch {
                JsonObject obj => obj[part],
                JsonArray list when int.TryParse(part,out int i) && i<list.Count => list[i],
                _ => null };
        return node;
    }

    private static string? Text(JsonObject? node,string key) =>
        node?[key] is JsonValue value && value.TryGetValue<string>(out var text)?text:null;

    internal static int Size(JsonNode? node) => node==null?4:Encoding.UTF8.GetByteCount(node.ToJsonString());
}
