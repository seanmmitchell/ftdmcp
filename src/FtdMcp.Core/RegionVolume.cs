namespace FtdMcp.Core;

public sealed partial class Request
{
    public string[]? Fields { get; set; }
    public int[]? Fit { get; set; }
    public string? Support { get; set; }
}

// Freeze one exterior cell on each face so a later fit query sees the original
// supports even for a box touching the survey boundary. No game references survive.
public sealed class RegionVolume
{
    private readonly int width,height,depth;
    private readonly int[] origin;
    private readonly char[] padded;
    private int Index(int x,int y,int z) => x+1+(width+2)*(y+1+(height+2)*(z+1));
    public string Cells { get; }
    public string SupportRevision { get; }

    public RegionVolume(int[] min,int[] max,Func<int,int,int,bool,char> read)
    {
        var cells=new char[VesselPlans.Volume(min,max)];
        origin=min.ToArray();
        width=max[0]-min[0]+1;
        height=max[1]-min[1]+1;
        depth=max[2]-min[2]+1;
        padded=new char[(width+2)*(height+2)*(depth+2)];
        int i=0;
        for (int z=-1;z<=depth;z++)
        for (int y=-1;y<=height;y++)
        for (int x=-1;x<=width;x++)
        {
            int outside=(x<0 || x==width?1:0)+(y<0 || y==height?1:0)+(z<0 || z==depth?1:0);
            if (outside>1) continue;
            char code=read(min[0]+x,min[1]+y,min[2]+z,outside!=0);
            padded[Index(x,y,z)]=code;
            if (outside==0) cells[i++]=code;
        }
        Cells=new string(cells);
        SupportRevision=ResultView.PageRevision(new[]{new string(padded)});
    }

    // A summed volume table makes each candidate box and support face a constant
    // number of lookups. Inclusive lower corners here are relative to the survey.
    private int[,,] Prefix(bool supports)
    {
        var sum=new int[width+3,height+3,depth+3];
        for (int z=1;z<=depth+2;z++)
        for (int y=1;y<=height+2;y++)
        for (int x=1;x<=width+2;x++)
        {
            char c=padded[Index(x-2,y-2,z-2)];
            bool include=supports?c=='#':c!='.';
            sum[x,y,z]=(include?1:0)+sum[x-1,y,z]+sum[x,y-1,z]+sum[x,y,z-1]
                -sum[x-1,y-1,z]-sum[x-1,y,z-1]-sum[x,y-1,z-1]+sum[x-1,y-1,z-1];
        }
        return sum;
    }

    private static bool Any(int[,,] s,int x,int y,int z,int dx,int dy,int dz)
    {
        x++; y++; z++;
        int a=x+dx,b=y+dy,c=z+dz;
        return s[a,b,c]-s[x,b,c]-s[a,y,c]-s[a,b,z]+s[x,y,c]+s[x,b,z]+s[a,y,z]-s[x,y,z]>0;
    }

    public static void Validate(int[]? fit,string? support)
    {
        if (fit==null && support!=null) throw new ArgumentException("Supply fit with support.");
        if (fit!=null && (fit.Length!=3 || fit.Any(n=>n<1 || n>8192)))
            throw new ArgumentException("Use three fit dimensions in the range 1 to 8192.");
        if (support is not (null or "none" or "below" or "any"))
            throw new ArgumentException("Use support=none, below or any.");
    }

    public (string Mask,int Count,int[][] Sample) Find(int[] fit,string support)
    {
        Validate(fit,support);
        int dx=fit[0],dy=fit[1],dz=fit[2],count=0;
        var blocked=Prefix(false);
        var solid=support=="none"?null:Prefix(true);
        var mask=new string('0',Cells.Length).ToCharArray();
        var sample=new List<int[]>();
        for (int z=0;z<=depth-dz;z++)
        for (int y=0;y<=height-dy;y++)
        for (int x=0;x<=width-dx;x++)
        {
            if (Any(blocked,x,y,z,dx,dy,dz)) continue;
            if (solid!=null && !Any(solid,x,y-1,z,dx,1,dz) &&
                (support=="below" || !(Any(solid,x,y+dy,z,dx,1,dz) ||
                    Any(solid,x-1,y,z,1,dy,dz) || Any(solid,x+dx,y,z,1,dy,dz) ||
                    Any(solid,x,y,z-1,dx,dy,1) || Any(solid,x,y,z+dz,dx,dy,1)))) continue;
            mask[x+width*(y+height*z)]='1';
            count++;
            if (sample.Count<8) sample.Add(new[]{origin[0]+x,origin[1]+y,origin[2]+z});
        }
        return (new string(mask),count,sample.ToArray());
    }
}
