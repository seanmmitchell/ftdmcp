using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Modding.Types;
using FtdMcp.Core;
using UnityEngine;

namespace FtdMcp.Mod;

internal sealed partial class VesselInspector
{
    private static char GeometryKind(Block b)
    {
        if(!b.IsAlive || b.IsDeleted) return '!';
        var item=b.item;
        string type=item.Code?.ClassName??"";
        if(b is Propeller or Rudder || type.IndexOf("Propeller",StringComparison.OrdinalIgnoreCase)>=0 ||
            type.IndexOf("Rudder",StringComparison.OrdinalIgnoreCase)>=0) return '@';
        if(Fairing.IsSlope(item.ComponentId.Guid) || (item.ExtraSettings.StructuralComponent &&
            (item.ComponentId.Name.IndexOf("slope",StringComparison.OrdinalIgnoreCase)>=0 ||
             item.ComponentId.Name.IndexOf("corner",StringComparison.OrdinalIgnoreCase)>=0))) return '/';
        return item.ExtraSettings.StructuralComponent && item.ComponentId.Guid!=VesselPlans.Pad &&
            (b.GetType()==typeof(Block) || b is WoodBlock) ? '#' : '+';
    }

    // Read only the static item mesh, in grid coordinates. No player camera, render targets or Unity objects created.
    private static bool DrawNative(ItemDefinition item,Vector3i cell,Quaternion rot,GeometryRaster image,int color,ref int triangles)
    {
        if(triangles<=0) return false;
        var mesh=item.GetSafeMesh();
        if(mesh==null || !mesh.HasMesh || mesh.VertCount<=0 || mesh.VertCount>4096 ||
            mesh.TriCount>triangles || mesh.vertices==null || mesh.triangles==null) return false;
        var vertices=mesh.vertices;
        var indices=mesh.triangles;
        if(indices.Count<3 || indices.Count%3!=0 || indices.Count/3>triangles || vertices.Count>4096) return false;
        triangles-=indices.Count/3;
        var points=new GeometryRaster.Vertex[vertices.Count];
        var p=(Vector3)cell;
        for(int i=0;i<points.Length;i++)
        {
            var v=p+rot*vertices[i];
            if(!(v.sqrMagnitude<1e9f)) return false;
            points[i]=image.Project(v.x,v.y,v.z);
        }
        for(int i=0;i<indices.Count;i+=3)
        {
            int a=indices[i],c=indices[i+1],d=indices[i+2];
            if((uint)a>=points.Length || (uint)c>=points.Length || (uint)d>=points.Length ||
               !image.Triangle(points[a],points[c],points[d],color)) return false;
        }
        return true;
    }

    private Reply GeometryTools(MainConstruct ship,AllConstruct grid,Request r)
    {
        bool fair=r.Action=="fair_hull";
        var basics=grid.AllBasicsRestricted;
        if(fair && !grid.IsMain) return Reply.Fail("Hull fairing is scoped to the main grid.");
        if((r.Min==null)!=(r.Max==null) || (fair && r.Min==null))
            return Reply.Fail("Supply both min and max for the editable hull region.");
        int[] boundsLo=Point(basics.GetMin()),boundsHi=Point(basics.GetMax());
        var map=new GeometryMap(r.Min??boundsLo,r.Max??boundsHi);
        int center=r.CenterX;
        if(center< -8192 || center>8192) return Reply.Fail("Use a local centerX within ±8192.");
        string view=(r.Plan??"plan").ToLowerInvariant();
        var (h,v,d)=GeometryMap.Axes(view);
        if(fair && (map.Min[0]>boundsLo[0] || map.Max[0]<boundsHi[0]))
            return Reply.Fail("Include the full port-to-starboard grid width in min/max. This prevents filling internal cavities.");
        if(fair && r.Material is not ("metal" or "alloy")) return Reply.Fail("Choose alloy or metal.");
        if(basics.AliveAndDead.Blocks.Count>200000)
            return Reply.Fail("This grid exceeds the 200,000-block survey limit. Use inspect_region instead.");
        // Restrict camera-independent output to one grid. Reserve the propeller races even if their
        // source block is outside the requested crop, and never fill damaged or occupied anchors.
        int reservedWork=0;
        foreach(var a in basics.AliveAndDead.Blocks)
        {
            if(a==null || a.IsDeleted || a is not (Propeller or Rudder) && GeometryKind(a)!='@') continue;
            if((reservedWork+=a.LocalPositionsCount)>12000) return Reply.Fail("Drive clearance budget exceeded.");
            var f=a.LocalForward;
            for(int i=0;i<a.LocalPositionsCount;i++)
            {
                var p=a.LocalPositions[i];
                for(int n=1;n<=8;n++)
                {
                    int x=p.x-f.x*n,y=p.y-f.y*n,z=p.z-f.z*n;
                    if(map.Inside(x,y,z)) map[x,y,z]='~';
                }
            }
        }
        GeometryRaster? image=!fair && r.GeometryImage ? new GeometryRaster(map,view) : null;
        var seen=new HashSet<Block>();
        int triangles=48000,native=0,fallback=0;
        var components=new List<object>();
        int componentCount=0;
        foreach(var (x,y,z) in map.Positions())
        {
            var block=basics.GetBlockViaLocalPosition(x,y,z);
            if(block==null) continue;
            char code=GeometryKind(block);
            map[x,y,z]=code;
            if(!seen.Add(block)) continue;
            if(code is '+' or '@' or '!')
            {
                if(componentCount++>=r.Offset && components.Count<PageSize)
                {
                    var min=Point(block.LocalPosition); var max=Point(block.LocalPosition);
                    for(int t=0;t<block.LocalPositionsCount;t++)
                    {
                        var pt=block.LocalPositions[t];
                        min[0]=Math.Min(min[0],pt.x);max[0]=Math.Max(max[0],pt.x);
                        min[1]=Math.Min(min[1],pt.y);max[1]=Math.Max(max[1],pt.y);
                        min[2]=Math.Min(min[2],pt.z);max[2]=Math.Max(max[2],pt.z);
                    }
                    components.Add(new { Block=Locator(block), Min=min, Max=max });
                }
            }
            if(image==null) continue;
            int color=code switch { '#' => 1, '/'=>2,'@'=>3,'!'=>4,_=>5 };
            if(DrawNative(block.item,block.LocalPosition,block.LocalRotation,image,color,ref triangles)) native++;
            else
            {
                fallback++;
                for(int i=0;i<block.LocalPositionsCount;i++)
                {
                    var q=block.LocalPositions[i];
                    if(map.Inside(q.x,q.y,q.z)) image.Cell(q.x,q.y,q.z,color);
                }
            }
        }
        if(fair)
        {
            bool KeepClear(int x,int y,int z)
            {
                if (r.Brief?.ClearCells.Any(c=>c[0]==x && c[1]==y && c[2]==z)==true) return true;
                // Do not plate over equipment, ladders, weapons, destroyed cells or decoration anchors.
                var p=new Vector3i(x,y,z);
                if(basics.GetSubConstructableViaLocalPosition(p)!=null ||
                   grid.DecorationsRestricted.GetDecorations(p,out var decals) && decals.Count>0) return true;
                foreach(var delta in Faces)
                {
                    var b=basics.GetBlockViaLocalPosition(p+delta);
                    if(b!=null && !GeometryMap.Hull(GeometryKind(b))) return true;
                }
                return false;
            }
            var ops=map.Tapers(center,r.Length,r.Material=="metal",KeepClear);
            foreach(var op in ops)
            {
                var p=op.Cell;
                var item=Resolve(op.Block!);
                var cells=NativeEditor.Footprint(item,new Vector3i(p[0],p[1],p[2]),op.Rotation!.Value);
                if(cells.Any(q=>!map.Inside(q.x,q.y,q.z) || map[q.x,q.y,q.z]!='\0'))
                    return Reply.Fail("Installed slope geometry changed. No fairing candidates returned.");
                var footprint=cells.Select(Point).ToArray();
                var denied=Authority.ConstraintDenied(ship,r.Requirements,op,footprint) ??
                    Authority.BriefConflict(ship,r.Brief,op,footprint);
                if(denied!=null) return Reply.Fail(denied);
            }
            return Data(ops.Length==0 ? "No safe mirrored shoulder found. Expand the region to include its wider end." :
                "Candidate pairs only. Review preview_edit clearance and carry the same requirements. Reinspect after partial execution.",
                new { map.Min,map.Max,CenterX=center,r.Material,Pairs=ops.Length/2,LimitReached=ops.Length==64 },ops:ops);
        }
        var rows=map.Project(view);
        var survey=map.Survey(center);
        object? proposed=null;
        if(r.Operations is { Length: >0 } additions)
        {
            if(additions.Length>256) return Reply.Fail("Use up to 256 additions for a geometry comparison.");
            var proposedCells=new HashSet<Vector3i>();
            bool Supported(Vector3i p) => proposedCells.Contains(p) ||
                basics.GetBlockViaLocalPosition(p) is { IsAlive:true, IsDeleted:false };
            int volume=0;
            foreach(var op in additions)
            {
                if(op==null || op.Action!="place" || (op.IsMainGrid()?"main":op.Grid)!=GridId(grid))
                    return Reply.Fail("Geometry comparison accepts placements on the current grid only.");
                var p=VesselPlans.Cell(op.Cell);
                var cell=new Vector3i(p[0],p[1],p[2]);
                var item=Resolve(op.Block??"");
                int orientation=NativeEditor.StoredRotation(item,NativeEditor.SemanticRotation(op,item,grid,Supported));
                var cells=NativeEditor.Footprint(item,cell,orientation);
                if((volume+=cells.Length)>8192) return Reply.Fail("Overlay exceeds 8192 cells.");
                foreach(var q in cells)
                {
                    if(!map.Inside(q.x,q.y,q.z)) return Reply.Fail("Include each proposed footprint inside min/max.");
                    if(!GeometryMap.Empty(map[q.x,q.y,q.z])) return Reply.Fail("Overlapping proposed or existing blocks.");
                    proposedCells.Add(q);
                    map[q.x,q.y,q.z]=Fairing.IsSlope(item.ComponentId.Guid) ? '/' :
                        item.ExtraSettings.StructuralComponent ? '#' : '+';
                }
                if(image==null) continue;
                if(DrawNative(item,cell,Quats.IndexToQuaternion(orientation),image,6,ref triangles)) native++;
                else
                {
                    fallback++;
                    foreach(var q in cells) image.Cell(q.x,q.y,q.z,6);
                }
            }
            proposed=new { Rows=map.Project(view), Survey=map.Survey(center), AddedCells=volume,
                Advisory="The image includes proposed additions in violet. Use preview_edit to check supports, drive clearance and constraints." };
        }
        object? overlay=null;
        if (r.SelectionId!=null)
        {
            var set=Selection(ship,r.ShipId,r.SelectionId);
            if (set.Grid!="all" && set.Grid!=GridId(grid)) return Reply.Fail("Choose the selection grid.");
            var mask=Enumerable.Range(0,map.Size(v)).Select(_=>new string('.',map.Size(h)).ToCharArray()).ToArray();
            int clipped=0,exceptions=0;
            foreach (var m in set.Members)
            {
                if (m.Grid!=GridId(grid)) { clipped++; continue; }
                bool issue=Problem(m,ship,r.Brief)!=null;
                if (issue) exceptions++;
                bool outside=false;
                foreach (var c in m.Cells.DefaultIfEmpty(m.Anchor))
                {
                    if (!map.Inside(c.x,c.y,c.z)) { outside=true; continue; }
                    var p=Point(c);
                    ref var mark=ref mask[map.Max[v]-p[v]][p[h]-map.Min[h]];
                    if (mark!='!') mark=issue?'!':'*';
                }
                if (outside) clipped++;
            }
            if (image!=null)
                for (int y=0;y<mask.Length;y++)
                for (int x=0;x<mask[y].Length;x++)
                {
                    if (mask[y][x]=='.') continue;
                    var p=new int[3];
                    p[h]=x+map.Min[h]; p[v]=map.Max[v]-y; p[d]=map.Max[d];
                    image.Cell(p[0],p[1],p[2],mask[y][x]=='!'?8:7,true);
                }
            overlay=new { r.SelectionId, Count=set.Members.Length,Clipped=clipped,Exceptions=exceptions,
                Legend="* selected (white), ! exception (pink), . outside selection",Rows=mask.Select(line=>new string(line)).ToArray() };
        }
        return Data("Rows run top to bottom. Occupancy includes damaged cells. Gaps and walkability are local estimates, not leak or path tests.",
            new { Grid=GridId(grid), map.Min,map.Max, View=view, Horizontal="+"+"XYZ"[h], Top="+"+"XYZ"[v],
                LookingFrom="+"+"XYZ"[d], GeometryMap.Legend, Rows=rows, Survey=survey, Proposed=proposed, Selection=overlay,
                Components=components, ComponentCount=componentCount, NativeMeshBlocks=native, FootprintFallbacks=fallback,
                Raster=image==null ? null : new {image.Width,image.Height, Pixels=Convert.ToBase64String(image.Pixels)} },
            Next(r.Offset,componentCount));
    }
}
