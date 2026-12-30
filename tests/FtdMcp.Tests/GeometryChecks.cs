using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using FtdMcp.Core;
using FtdMcp.Host;
using ModelContextProtocol.Protocol;

public static class GeometryChecks
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
    private static void Reject(Action call)
    {
        try { call(); }
        catch(ArgumentException) { return; }
        throw new Exception("Expected invalid geometry to be rejected.");
    }
    private sealed class ImageBridge(GeometryRaster raster): IBuilder
    {
        public Reply Send(Request request)
        {
            Check(request.Action=="inspect_geometry" && request.GeometryImage && request.Protocol==LiveEdits.Protocol,
                "Image request did not use the live geometry protocol.");
            return new Reply { Ok=true,Protocol=request.Protocol,DataJson=JsonSerializer.Serialize(
                new { View=request.Plan, Raster=new { raster.Width,raster.Height,Pixels=Convert.ToBase64String(raster.Pixels) } }) };
        }
    }

    public static void Verify()
    {
        Reject(()=>new GeometryMap([0,0,0],[255,255,1]));
        Reject(()=>new GeometryMap([0,0,0],[256,0,0]));
        Reject(()=>new GeometryMap([0,0,1],[0,0,0]));
        Reject(()=>GeometryMap.Axes("wrong"));
        Check(GeometryFace.Adjacent([0,0,1],[0,0,0])==-3,"Forward-mounted transmitter must connect aft.");
        Check(GeometryFace.Backing([-3,-1,1])==-3 && GeometryFace.Axis("up")==2,"Outward classification.");
        Reject(()=>GeometryFace.Adjacent([0,0,0],[0,1,1]));
        Reject(()=>GeometryFace.Backing([1,-3]));
        Reject(()=>GeometryFace.Backing([-1,1]));

        var map=new GeometryMap([-3,-1,0],[3,1,5]);
        for(int z=0;z<=5;z++)
        for(int x=-1;x<=1;x++) map[x,0,z]='#';
        map[-2,0,0]=map[2,0,0]='#';
        Check(map.Project("plan").SequenceEqual(["..###..","..###..","..###..","..###..","..###..",".#####."]),
            "Plan view must have the bow up and port on the left.");
        Check(map.Project("profile")[1]=="######" && map.Project("section")[1]==".#####.","Orthographic alignment.");
        var report=JsonSerializer.SerializeToElement(map.Survey(0));
        Check(report.GetProperty("HullOutline").GetProperty("PeakSlopeChange").GetInt32()==1 &&
            report.GetProperty("HullAsymmetricPairs").GetInt32()==0,"Detect the mirrored shoulder.");
        var ops=map.Tapers(0,4,false,(_,_,_)=>false);
        Check(ops.Length==2 && ops[0].Rotation==18 && ops[1].Rotation==16 &&
            ops[0].Cell.SequenceEqual([-2,0,1]) && ops[1].Cell.SequenceEqual([2,0,1]) &&
            ops.All(o=>o.Block==Fairing.Slope(false,4).ToString() && o.Action=="place"),"Mirrored fairing pair.");
        map[2,0,3]='~';
        ops=map.Tapers(0,4,true,(_,_,_)=>false);
        Check(ops.Length==2 && ops.All(o=>o.Block==Fairing.Slope(true,2).ToString()),"Leave both propeller races clear.");
        Check(map.Tapers(0,4,true,(x,_,z)=>z==1 && x<0).Length==0,"A blocked side must suppress its mirror.");
        map[-2,0,1]='!';
        Check(map.Tapers(0,4,false,(_,_,_)=>false).Length==0,"Do not fill a damaged shoulder.");
        map[-2,0,1]='\0';
        map[2,0,3]='\0';
        map[-2,0,0]=map[2,0,0]='\0';
        map[-2,0,5]=map[2,0,5]='#';
        Check(map.Tapers(0,3,false,(_,_,_)=>false).Select(x=>x.Rotation).SequenceEqual(new int?[]{19,17}),"Aft orientation.");
        Reject(()=>map.Tapers(0,5,false,(_,_,_)=>false));
        var raster=new GeometryRaster(map,"plan");
        raster.Cell(0,0,2,1);
        int i=raster.Width/2+(int)raster.Project(0,0,2).Y*raster.Width;
        Check(raster.Pixels[i]/16==1,"Cell raster missing.");
        raster.Triangle(raster.Project(-1,1,1),raster.Project(1,1,1),raster.Project(0,1,3),2);
        raster.Cell(0,-1,2,4);
        Check(raster.Pixels[i]/16==2,"Mesh should occlude cells beneath it.");
        var response=new BuilderTools(new ImageBridge(raster)).InspectGeometry("test",image:true);
        Check(response.Content[0] is TextContentBlock body && !body.Text.Contains("Raster") &&
            response.Content[1] is ImageContentBlock image && image.MimeType=="image/png","Bridge data leaked into text.");
        var bytes=((ImageContentBlock)response.Content[1]).DecodedData.ToArray();
        Check(bytes.AsSpan(1,3).SequenceEqual("PNG"u8) && BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16))==raster.Width,
            "Bad PNG header.");
        using var stream=new MemoryStream(bytes,41,BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(33)));
        using var unzip=new ZLibStream(stream,CompressionMode.Decompress);
        var scan=new byte[(3*raster.Width+1)*raster.Height];
        unzip.ReadExactly(scan);
        Check(unzip.ReadByte()==-1 && scan[0]==0 && scan[1]==13 && scan[2]==24,"Unexpected scanline output.");
    }
}
