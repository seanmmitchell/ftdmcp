namespace FtdMcp.Core;

public sealed partial class Request
{
    public int CenterX { get; set; }
    public bool GeometryImage { get; set; }
}

// A signed direction is axis + 1, negated for port, down or aft.
public static class GeometryFace
{
    public static int Axis(string text) => text.ToLowerInvariant() switch
    {
        "port" or "left" => -1, "starboard" or "right" => 1,
        "up" => 2, "down" => -2, "forward" => 3, "aft" => -3,
        _ => throw new ArgumentException("Use outward, connector, port, starboard, up, down, forward or aft.")
    };

    public static int Adjacent(int[] cell,int[] other)
    {
        VesselPlans.Cell(cell);
        VesselPlans.Cell(other);
        int face=0;
        for(int i=0;i<3;i++)
        {
            int delta=other[i]-cell[i];
            if(delta==0) continue;
            if(face!=0 || Math.Abs(delta)!=1) throw new ArgumentException("attachTo must share one face with cell.");
            face=delta*(i+1);
        }
        return face!=0 ? face : throw new ArgumentException("attachTo must be a neighbouring cell.");
    }

    public static int Backing(IEnumerable<int> supports)
    {
        var faces=new HashSet<int>(supports);
        var possible=faces.Where(i=>!faces.Contains(-i)).ToArray();
        return possible.Length==1 ? possible[0] :
            throw new ArgumentException("The backing face is ambiguous. Specify attachTo or an explicit direction.");
    }
}

// Cell classes are the authoritative grid occupancy. A sloped block still reserves the whole cell.
public sealed class GeometryMap
{
    public readonly int[] Min,Max;
    private readonly char[,,] cells;
    public static readonly string Legend=". empty, # hull, / slope, + other, @ propulsion or rudder, ! destroyed, ~ reserved drive clearance";
    public GeometryMap(int[] min,int[] max)
    {
        Min=VesselPlans.Cell(min).ToArray();
        Max=VesselPlans.Cell(max).ToArray();
        if(Enumerable.Range(0,3).Any(i=>Max[i]<Min[i] || Max[i]-Min[i]>=256) ||
            (long)Size(0)*Size(1)*Size(2)>65536)
            throw new ArgumentException("Choose a smaller inclusive min/max region, up to 65,536 cells and 256 m per axis.");
        cells=new char[Size(0),Size(1),Size(2)];
    }
    public int Size(int axis)=>Max[axis]-Min[axis]+1;
    public bool Inside(int x,int y,int z)=>x>=Min[0] && x<=Max[0] && y>=Min[1] && y<=Max[1] && z>=Min[2] && z<=Max[2];
    public char this[int x,int y,int z]
    {
        get => Inside(x,y,z) ? cells[x-Min[0],y-Min[1],z-Min[2]] : '?';
        set => cells[x-Min[0],y-Min[1],z-Min[2]]=value;
    }
    public static bool Empty(char c)=> c is '\0' or '~';
    public static bool Hull(char c)=> c is '#' or '/';
    public IEnumerable<(int X,int Y,int Z)> Positions()
    {
        for(int z=Min[2];z<=Max[2];z++)
        for(int y=Min[1];y<=Max[1];y++)
        for(int x=Min[0];x<=Max[0];x++)
            yield return (x,y,z);
    }
    public static (int H,int V,int D) Axes(string view)=>view switch
    {
        "plan" => (0,2,1), "profile" => (2,1,0), "section" => (0,1,2),
        _ => throw new ArgumentException("Choose plan, profile or section.")
    };
    public string[] Project(string view)
    {
        var (h,v,d)=Axes(view);
        int[] p=new int[3];
        var rows=new List<string>();
        for(p[v]=Max[v];p[v]>=Min[v];p[v]--)
        {
            var row=new char[Size(h)];
            for(p[h]=Min[h];p[h]<=Max[h];p[h]++)
            {
                char c='\0';
                for(p[d]=Max[d];p[d]>=Min[d];p[d]--)
                {
                    char block=this[p[0],p[1],p[2]];
                    if(block=='\0') continue;
                    c=block;
                    if(!Empty(c)) break;
                }
                row[p[h]-Min[h]]=c=='\0' ? '.' : c;
            }
            rows.Add(new string(row));
        }
        return rows.ToArray();
    }

    public object Survey(int center)
    {
        int occupied=0,exposed=0,damaged=0,walk=0,gaps=0,steps=0,asymmetry=0,reserved=0;
        var holes=new List<int[]>(); var edges=new List<int[]>(); var clear=new List<int[]>();
        int blockMinX=Max[0],blockMinY=Max[1],blockMinZ=Max[2],blockMaxX=Min[0],blockMaxY=Min[1],blockMaxZ=Min[2];
        var port=new int?[Size(2)]; var starboard=new int?[Size(2)];
        var surface=new List<int[]>();
        foreach(var (x,y,z) in Positions())
        {
            char c=this[x,y,z];
            if(c=='~') reserved++;
            if(c=='!') damaged++;
            char opposite=this[2*center-x,y,z];
            if(x>center && opposite!='?' && Hull(c)!=Hull(opposite)) asymmetry++;
            if(!Empty(c))
            {
                int station=z-Min[2];
                if(Hull(c))
                {
                    port[station]=Math.Min(port[station]??x,x);
                    starboard[station]=Math.Max(starboard[station]??x,x);
                }
                occupied++;
                blockMinX=Math.Min(x,blockMinX); blockMinY=Math.Min(y,blockMinY); blockMinZ=Math.Min(z,blockMinZ);
                blockMaxX=Math.Max(x,blockMaxX); blockMaxY=Math.Max(y,blockMaxY); blockMaxZ=Math.Max(z,blockMaxZ);
                void Face(char neighbor,int axis)
                {
                    if(!Empty(neighbor)) return;
                    exposed++;
                    if(surface.Count<24) surface.Add(new[]{x,y,z,axis});
                }
                Face(this[x+1,y,z],1); Face(this[x-1,y,z],-1);
                Face(this[x,y+1,z],2); Face(this[x,y-1,z],-2);
                Face(this[x,y,z+1],3); Face(this[x,y,z-1],-3);
                continue;
            }
            if(c=='~') continue;
            if(this[x,y-1,z]=='#' && this[x,y+1,z]=='\0')
            {
                walk++;
                if(clear.Count<12) clear.Add(new[]{x,y,z});
            }
            bool xGap=Hull(this[x-1,y,z]) && Hull(this[x+1,y,z]);
            bool zGap=Hull(this[x,y,z-1]) && Hull(this[x,y,z+1]);
            bool yGap=Hull(this[x,y-1,z]) && Hull(this[x,y+1,z]);
            if(xGap || zGap || yGap)
            {
                gaps++;
                if(holes.Count<24) holes.Add(new[]{x,y,z});
            }
            if((this[x-1,y,z]=='#' || this[x+1,y,z]=='#') &&
                (this[x,y,z-1]=='#' || this[x,y,z+1]=='#') && !xGap && !zGap)
            {
                steps++;
                if(edges.Count<24) edges.Add(new[]{x,y,z});
            }
        }
        int peak=0;
        var bends=new List<int[]>();
        foreach(var edge in new[]{port,starboard})
        for(int i=1;i<edge.Length-1;i++)
        {
            int? change=edge[i-1]-2*edge[i]+edge[i+1];
            if(change is not int delta || delta==0) continue;
            peak=Math.Max(peak,Math.Abs(delta));
            if(bends.Count<24) bends.Add(new[]{edge[i]!.Value,i+Min[2],delta});
        }
        return new { Occupied=occupied, Free=Size(0)*Size(1)*Size(2)-occupied-reserved, Reserved=reserved, Destroyed=damaged,
            OccupiedBounds=occupied==0 ? null : new { Min=new[]{blockMinX,blockMinY,blockMinZ},Max=new[]{blockMaxX,blockMaxY,blockMaxZ} },
            ExposedFacesWithinRegion=exposed, SurfaceXYZSignedAxis=surface, HullAsymmetricPairs=asymmetry, CenterX=center,
            HullOutline=new { FirstZ=Min[2], PortX=port, StarboardX=starboard, PeakSlopeChange=peak, BendsXZDelta=bends },
            PossibleSingleCellGaps=gaps, GapSamples=holes, SquareShoulders=steps, ShoulderSamples=edges,
            TwoMetreHeadroom=walk, StandingSamples=clear };
    }

    // Both sides need an existing structural shoulder, continuous backing and clear space
    // all the way out to the edge. No removals, occupied cells or sweep into a service cavity.
    public EditOp[] Tapers(int center,int length,bool metal,Func<int,int,int,bool> keepClear)
    {
        if(length<1 || length>4) throw new ArgumentException("Use a taper length of 1 to 4 metres.");
        if(center<=Min[0] || center>=Max[0]) throw new ArgumentException("Include both sides of centerX.");
        var used=new HashSet<(int,int,int)>();
        var ops=new List<EditOp>();
        int radius=Math.Min(center-Min[0],Max[0]-center);
        var port=new int[Size(2)]; var starboard=new int[Size(2)];
        for(int y=Min[1];y<=Max[1];y++)
        {
            // Only outline cells can be faired. Include equipment and wreckage when deciding the outline.
            for(int z=Min[2];z<=Max[2];z++)
            {
                int a=Min[0],b=Max[0];
                while(a<=center && Empty(this[a,y,z])) a++;
                while(b>=center && Empty(this[b,y,z])) b--;
                port[z-Min[2]]=center-a;
                starboard[z-Min[2]]=b-center;
            }
            foreach(int direction in new[]{1,-1})
            for(int j=0;j<Size(2)-1;j++)
            {
                int z=direction>0 ? Min[2]+j : Max[2]-j;
                int distance=port[z-Min[2]];
                if(distance<1 || distance>radius || distance!=starboard[z-Min[2]] ||
                    this[center-distance,y,z]!='#' || this[center+distance,y,z]!='#') continue;
                int n=0;
                while(n<length)
                {
                    int q=z+direction*(n+1);
                    if(q<Min[2] || q>Max[2] || port[q-Min[2]]!=distance-1 ||
                        starboard[q-Min[2]]!=distance-1) break;
                    bool Ok(int x,int sign)=>this[x,y,q]=='\0' && this[x-sign,y,q]=='#' &&
                        !used.Contains((x,y,q)) && !keepClear(x,y,q);
                    if(!Ok(center+distance,1) || !Ok(center-distance,-1)) break;
                    n++;
                }
                if(n==0) continue;
                foreach(int sign in new[]{-1,1})
                {
                    int x=center+sign*distance;
                    for(int i=1;i<=n;i++) used.Add((x,y,z+direction*i));
                    int rot=(sign==1 ? 16 : 18)+(direction>0 ? 0 : 1);
                    ops.Add(new EditOp { Key="fair"+ops.Count, Block=Fairing.Slope(metal,n).ToString(),
                        Cell=new[]{x,y,z+direction},Rotation=rot,Grid="main" });
                }
                if(ops.Count==64) return ops.ToArray();
            }
        }
        return ops.ToArray();
    }
}
