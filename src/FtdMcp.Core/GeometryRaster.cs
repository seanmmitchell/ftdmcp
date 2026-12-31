namespace FtdMcp.Core;

// Orthographic depth buffer. A single palette byte per pixel keeps the bridge payload bounded.
// Colors are class x 16 + brightness. Mesh coordinates and transforms stay in the game process.
public sealed class GeometryRaster
{
    private readonly int horizontal,vertical,depth;
    private readonly GeometryMap map;
    private readonly float[] zBuffer;
    public readonly byte[] Pixels;
    private readonly float scale;
    public readonly int Width,Height;
    private int remaining=4_000_000;
    public GeometryRaster(GeometryMap map,string view)
    {
        this.map=map;
        (horizontal,vertical,depth)=GeometryMap.Axes(view);
        scale=Math.Min(36f,448f/Math.Max(map.Size(horizontal),map.Size(vertical)));
        Width=(int)Math.Ceiling(map.Size(horizontal)*scale);
        Height=(int)Math.Ceiling(map.Size(vertical)*scale);
        Pixels=new byte[Width*Height];
        zBuffer=new float[Pixels.Length];
        for(int i=0;i<zBuffer.Length;i++) zBuffer[i]=float.NegativeInfinity;
    }

    public readonly struct Vertex(float x,float y,float z)
    {
        public readonly float X=x,Y=y,Z=z;
    }

    public Vertex Project(float x,float y,float z)
    {
        float Coord(int i)=>i==0 ? x : i==1 ? y : z;
        return new Vertex((Coord(horizontal)-map.Min[horizontal]+.5f)*scale,
            (map.Max[vertical]-Coord(vertical)+.5f)*scale,Coord(depth));
    }

    private void Pixel(int x,int y,float d,int color)
    {
        int i=y*Width+x;
        if(d<map.Min[depth]-.501f || d>map.Max[depth]+.501f || !(d>zBuffer[i])) return;
        Pixels[i]=(byte)color;
        zBuffer[i]=d;
    }

    public void Cell(int x,int y,int z,int color,bool overlay=false)
    {
        var center=Project(x,y,z);
        int x0=Math.Max(0,(int)Math.Round(center.X-scale*.5f)),x1=Math.Min(Width,(int)Math.Round(center.X+scale*.5f));
        int y0=Math.Max(0,(int)Math.Round(center.Y-scale*.5f)),y1=Math.Min(Height,(int)Math.Round(center.Y+scale*.5f));
        for(int row=y0;row<y1;row++)
        for(int col=x0;col<x1;col++)
            Pixel(col,row,overlay?map.Max[depth]+.5f:center.Z+.499f,color*16+(scale>=8 && (col==x0 || row==y0) ? 4 : 10));
    }

    public bool Triangle(Vertex a,Vertex b,Vertex c,int color)
    {
        float ux=b.X-a.X,uy=b.Y-a.Y,uz=(b.Z-a.Z)*scale;
        float vx=c.X-a.X,vy=c.Y-a.Y,vz=(c.Z-a.Z)*scale;
        float det=ux*vy-uy*vx;
        if(float.IsNaN(det) || float.IsInfinity(det) || Math.Abs(det)<.0001f) return true;
        int x0=Math.Max(0,(int)Math.Floor(Math.Min(a.X,Math.Min(b.X,c.X))));
        int x1=Math.Min(Width,(int)Math.Ceiling(Math.Max(a.X,Math.Max(b.X,c.X))));
        int y0=Math.Max(0,(int)Math.Floor(Math.Min(a.Y,Math.Min(b.Y,c.Y))));
        int y1=Math.Min(Height,(int)Math.Ceiling(Math.Max(a.Y,Math.Max(b.Y,c.Y))));
        if(x1<=x0 || y1<=y0) return true;
        if((remaining-=(x1-x0)*(y1-y0))<0) return false;
        float nx=uy*vz-uz*vy,ny=uz*vx-ux*vz;
        double light=Math.Sign(det)*(.78*det-.34*nx-.5*ny)/Math.Sqrt(nx*nx+ny*ny+det*det);
        int paint=color*16+4+(int)(11*Math.Max(0,Math.Min(1,light)));
        for(int row=y0;row<y1;row++)
        for(int col=x0;col<x1;col++)
        {
            float dx=col+.5f-a.X,dy=row+.5f-a.Y;
            float s=(dx*vy-dy*vx)/det,t=(ux*dy-uy*dx)/det;
            if(s<-.00001f || t<-.00001f || s+t>1.00001f) continue;
            Pixel(col,row,a.Z+(b.Z-a.Z)*s+(c.Z-a.Z)*t,paint);
        }
        return true;
    }
}
