using System.Text;
using BrilliantSkies.Core.Types;
using FtdMcp.Core;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private static bool OverLimit(Reply reply) => Encoding.UTF8.GetByteCount(reply.DataJson??"")>ResultView.InlineBytes;

    private static Reply InlinePage(Reply reply,Request r,int total,int returned)
    {
        if (r.Detail!=null) reply.Display=new ResultView { DetailUsed="full",Total=total,Returned=returned,ReadTool=r.Action };
        return reply;
    }

    private static Reply SelectionPage(MainConstruct ship,Frozen set,Request r)
    {
        int size=LiveOptions.Current.PageSize;
        if (r.Sample is <1 or >16 || r.Sample!=null && (r.Offset!=0 || r.Detail is "exceptions" or "summary"))
            return Reply.Fail("Use sample=1..16 without offset, summary or exceptions.");
        if (r.Offset>0 && r.Detail is "summary" or "auto")
            return Reply.Fail("Page using detail=full or exceptions.");
        var info=new SelectionInfo { SelectionId=set.Id,ShipId=set.ShipId,Source=set.Source,Grid=set.Grid,
            Revision=set.Revision,ExpiresAtUnixMs=set.Expires,Count=set.Members.Length };
        var view=new ResultView { Total=info.Count,ReadTool="inspect_selection" };
        var problems=new string?[info.Count];
        var exceptions=new List<int>();
        static void Count(Dictionary<string,int> counts,string key)
        {
            counts.TryGetValue(key,out int count);
            counts[key]=count+1;
        }
        bool fresh=r.Action is "inspect_region" or "inspect_damage";
        double mass=0;
        for (int i=0;i<info.Count;i++)
        {
            var m=set.Members[i];
            Count(info.ByKind,m.Kind);
            Count(info.ByMaterial,m.Material);
            bool isProtected=fresh?m.Protected:Protected(m,r.Brief);
            if (isProtected) info.Protected++;
            if (m.Kind!="missing") info.OccupiedCells+=m.Cells.Length;
            if (m.Mass.HasValue) mass+=m.Mass.Value;
            if (set.Grid!="all")
            {
                foreach (var cell in m.Cells.DefaultIfEmpty(m.Anchor))
                {
                    info.Min??=Point(cell);
                    info.Max??=Point(cell);
                    info.Min[0]=Math.Min(info.Min[0],cell.x); info.Max[0]=Math.Max(info.Max[0],cell.x);
                    info.Min[1]=Math.Min(info.Min[1],cell.y); info.Max[1]=Math.Max(info.Max[1],cell.y);
                    info.Min[2]=Math.Min(info.Min[2],cell.z); info.Max[2]=Math.Max(info.Max[2],cell.z);
                }
            }
            if (Problem(m,ship,isProtected,fresh) is not string problem) continue;
            problems[i]=problem;
            exceptions.Add(i);
            Count(view.Reasons,problem);
            if (problem=="stale") info.Stale++;
            else if (problem is "changed" or "protection_changed") info.Changed++;
            else info.Unavailable++;
        }
        info.Kind=info.ByKind.Count>1?"mixed":info.ByKind.Keys.FirstOrDefault()??"blockRoot";
        if (!info.ByKind.ContainsKey("missing")) info.EstimatedMass=Round(mass);
        view.ExceptionTotal=exceptions.Count;
        if (r.Detail=="exceptions")
        {
            view.ViewRevision=ResultView.PageRevision(exceptions.Select(i=>set.Id+"|"+i+"|"+problems[i]));
            if (r.ViewRevision!=null && r.ViewRevision!=view.ViewRevision)
                return Reply.Fail("Selection exceptions changed. Restart at offset 0 without viewRevision.");
        }
        Reply Render(string mode)
        {
            bool compact=mode=="summary";
            bool full=mode=="full";
            IEnumerable<int> indices=full?Enumerable.Range(0,info.Count):exceptions;
            int total=full?info.Count:exceptions.Count;
            var rows=new List<object>();
            foreach (int i in indices.Skip(r.Offset).Take(compact?3:r.Sample??size))
            {
                var m=set.Members[i];
                object? block=null;
                if (full && problems[i]==null && m.Original!.TryGetTarget(out var b)) block=BlockInfo(b);
                rows.Add(new { Key=i, m.Grid,Cell=Point(m.Anchor),m.Kind,m.Name,m.Item,m.Rotation,m.Material,
                    m.Structural,HealthPercent=m.Health,m.Protected,Reason=problems[i],
                    Occupied=full?m.Cells.Select(Point).ToArray():null,Block=block });
            }
            int next=r.Offset+rows.Count;
            var reply=Data("Frozen selection. Use inspect_selection with detail=full or exceptions. "+
                (exceptions.Count==0?"Preview to check support and permissions.":"Inspect exceptions before editing. Use validOnly to explicitly omit them."),
                new { set.Scope,Offset=r.Offset,Members=rows },!compact && next<total?next:null);
            view.DetailUsed=mode;
            view.Returned=rows.Count;
            reply.Selection=info;
            reply.Display=view;
            return reply;
        }
        string detail=r.Detail??"auto";
        if (detail!="auto") return Render(detail);
        if (info.Count>size) return Render("summary");
        var small=Render("full");
        return OverLimit(small)?Render("summary"):small;
    }

    private Reply SelectionTool(MainConstruct ship,Request r)
    {
        var set=Selection(ship,r.ShipId,r.SelectionId);
        if (r.Action=="inspect_selection") return SelectionPage(ship,set,r);
        if (r.Action=="release_selection")
        {
            selections.Remove(set);
            return new Reply { Ok=true, Message="Selection released. Derived selections and previews remain available." };
        }
        if (r.Plan=="filter" && r.Filter!=null && r.OtherSelectionId==null)
        {
            var f=r.Filter;
            if (f.Material!=null && !KnownMaterial(f.Material)) return Reply.Fail("Use a native armor material or unknown.");
            if (f.Kind is not (null or "blockRoot" or "destroyed" or "missing"))
                return Reply.Fail("Choose kind blockRoot, destroyed or missing.");
            if (f.Rotation is <0 or >23 || f.MinimumHealthPercent is <0 or >100 || f.Exclude?.Length>64 ||
                f.FullyContained && f.Bounds==null)
                return Reply.Fail("Use rotation 0..23, health 0..100, up to 64 exclusions and bounds for fullyContained.");
            if (f.Grid!=null && (GridId(Grid(ship,f.Grid))!=f.Grid || set.Grid!="all" && set.Grid!=f.Grid))
                return Reply.Fail("Choose a grid within this selection.");
            var boxes=f.Exclude??Array.Empty<SelectionBox>();
            foreach (var box in f.Bounds==null?boxes:boxes.Append(f.Bounds))
            {
                if (box==null) return Reply.Fail("Missing exclusion bounds.");
                VesselPlans.Cell(box.Min);
                VesselPlans.Cell(box.Max);
                if (!Inside(new(box.Min[0],box.Min[1],box.Min[2]),box.Min,box.Max))
                    return Reply.Fail("Use ordered inclusive min/max bounds.");
            }
            if (set.Grid=="all" && f.Grid==null && (f.Bounds!=null || boxes.Length!=0))
                return Reply.Fail("Choose filter.grid for grid-local bounds.");
            Guid? item=f.Block!=null?Resolve(f.Block).ComponentId.Guid:null;
            bool Keep(Member m)
            {
                if (f.Kind!=null && f.Kind!=m.Kind || f.Grid!=null && f.Grid!=m.Grid || item!=null && m.Item!=item ||
                    f.Structural!=null && m.Structural!=f.Structural || f.Rotation!=null && m.Rotation!=f.Rotation ||
                    f.Material!=null && !f.Material.Equals(m.Material,StringComparison.OrdinalIgnoreCase) ||
                    f.MinimumHealthPercent!=null && !(m.Health>=f.MinimumHealthPercent) ||
                    f.ExcludeProtected && Protected(m,r.Brief) || f.ValidOnly && Problem(m,ship,r.Brief)!=null) return false;
                var cells=m.Cells.DefaultIfEmpty(m.Anchor);
                if (boxes.Any(box=>cells.Any(c=>Inside(c,box.Min,box.Max)))) return false;
                if (f.Bounds==null) return true;
                bool InBounds(Vector3i c)=>Inside(c,f.Bounds.Min,f.Bounds.Max);
                return f.FullyContained?cells.All(InBounds):cells.Any(InBounds);
            }
            return Freeze(ship,r,f.Grid??set.Grid,set.Members.Where(Keep),set.Revision);
        }
        if (r.Filter!=null || r.OtherSelectionId==null || r.Plan is not ("union" or "intersection" or "subtract"))
            return Reply.Fail("Provide filter alone or choose union, intersection or subtract with otherSelectionId.");
        var other=Selection(ship,r.ShipId,r.OtherSelectionId);
        if (other.Grid!=set.Grid) return Reply.Fail("Choose selections on the same grid.");
        var right=other.Members.ToDictionary(m=>m.Key);
        var result=new List<Member>();
        foreach (var m in set.Members)
        {
            bool common=right.TryGetValue(m.Key,out var n);
            if (common && (m.Kind!=n!.Kind || m.Revision!=n.Revision || m.Item!=n.Item || m.Protected!=n.Protected || m.Loss!=n.Loss ||
                m.Clipped!=n.Clipped || m.Original!=null && (!m.Original.TryGetTarget(out var a) ||
                    !n.Original!.TryGetTarget(out var b) || !ReferenceEquals(a,b))))
                return Reply.Fail("Conflicting member versions. Search again before combining.");
            if (common) right.Remove(m.Key);
            if (r.Plan=="union" || (r.Plan=="intersection")==common) result.Add(m);
        }
        if (r.Plan=="union") result.AddRange(other.Members.Where(m=>right.ContainsKey(m.Key)));
        return Freeze(ship,r,set.Grid,result);
    }
}
