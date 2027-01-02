using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Compression;
using System.Text.Json.Nodes;
using FtdMcp.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name="inspect_geometry", ReadOnly=true), Description("Read a ship-local orthographic plan, profile or section using live occupancy, component bounds, hull gaps, symmetry, shoulders, headroom and drive clearance. Supply optional inclusive min/max up to 65536 cells, 256 m per axis. For a slice set both depth bounds equal (Y plan, X profile, Z section). Set image=true for a native mesh PNG with cell fallback. Blue hull, turquoise slopes, gold systems, green propulsion, red wreckage. Optional operations compare proposed placements in violet, e.g. fair_hull Suggestions. Offset pages components. Optional selectionId highlights frozen footprints in white and exceptions in pink. Does not move the camera.")]
    public CallToolResult InspectGeometry(string shipId,string view="plan",int[]? min=null,int[]? max=null,string? grid=null,
        bool image=false,int centerX=0,int offset=0,EditOp[]? operations=null,string? selectionId=null)
    {
        var response=SavedResults.Owns(selectionId)?SavedResults.Unsupported():LiveReply(new Request { Action="inspect_geometry", ShipId=shipId, Grid=grid, Min=min, Max=max,
            SelectionId=selectionId,GeometryImage=image, Plan=view, CenterX=centerX, Offset=offset,Operations=operations });
        var content=new List<ContentBlock>();
        var text=Output(response,data=>
        {
            if (data["Raster"] is not JsonObject raster) return;
            data.Remove("Raster");
            var png=GeometryPng.Encode(raster["Width"]!.GetValue<int>(),raster["Height"]!.GetValue<int>(),
                Convert.FromBase64String(raster["Pixels"]!.GetValue<string>()));
            content.Add(ImageContentBlock.FromBytes(png,"image/png"));
        });
        content.Insert(0,new TextContentBlock { Text=text });
        return new CallToolResult { Content=content,IsError=!response.Ok };
    }

    [McpServerTool(Name="fair_hull",ReadOnly=true), Description("Suggest additive paired slopes along mirrored port/starboard shoulders on the main hull, up to 32 pairs. Supply inclusive min/max with full beam and a bounded length and height. Set material to alloy or metal and transitionLength 1–4. Keeps equipment, damaged cells and propeller races clear. Inspect geometry, pass Suggested to preview_edit with the same requirements and review clearance before applying.")]
    public string FairHull(string shipId,int[] min,int[] max,string material="alloy",int transitionLength=4,int centerX=0,ShipRequirements? requirements=null) =>
        Live(new Request { Action="fair_hull", ShipId=shipId, Min=min, Max=max, Material=material, Length=transitionLength,
            CenterX=centerX, Requirements=requirements });
}

// Host-side encoding avoids Unity texture allocation, camera capture and any system-specific image codecs.
internal static class GeometryPng
{
    private static readonly (int r,int g,int b)[] Palette=
        [(13,24,38),(137,187,224),(84,226,213),(140,231,151),(255,102,93),(255,199,101),(193,156,255),(255,255,255),(255,52,160)];

    public static byte[] Encode(int w,int h,byte[] indices)
    {
        if(w<1 || h<1 || w>450 || h>450 || indices.Length!=w*h) throw new InvalidDataException("Invalid geometry image dimensions.");
        using var output=new MemoryStream();
        output.Write(new byte[]{137,80,78,71,13,10,26,10});
        static byte[] Big(int n)
        {
            var bytes=new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes,n);
            return bytes;
        }
        void Chunk(ReadOnlySpan<byte> type,ReadOnlySpan<byte> data)
        {
            output.Write(Big(data.Length));
            uint crc=uint.MaxValue;
            void Append(ReadOnlySpan<byte> bytes)
            {
                output.Write(bytes);
                foreach(byte b in bytes)
                {
                    crc^=b;
                    for(int t=0;t<8;t++) crc=(crc&1)!=0 ? (crc>>1)^0xedb88320u : crc>>1;
                }
            }
            Append(type); Append(data); output.Write(Big(unchecked((int)~crc)));
        }
        Chunk("IHDR"u8,[..Big(w),..Big(h),8,2,0,0,0]);
        using var stream=new MemoryStream();
        using(var zip=new ZLibStream(stream,CompressionLevel.Fastest,true))
        {
            var scan=new byte[1+3*w];
            for(int y=0;y<h;y++)
            {
                for(int x=0;x<w;x++)
                {
                    int b=indices[y*w+x];
                    if(b/16>=Palette.Length) throw new InvalidDataException("Invalid geometry palette.");
                    var rgb=Palette[b/16];
                    int brightness=b==0 ? 25 : 10+b%16;
                    scan[1+x*3]=(byte)(rgb.r*brightness/25);
                    scan[2+x*3]=(byte)(rgb.g*brightness/25);
                    scan[3+x*3]=(byte)(rgb.b*brightness/25);
                }
                zip.Write(scan);
            }
        }
        Chunk("IDAT"u8,stream.ToArray());
        Chunk("IEND"u8,[]);
        return output.ToArray();
    }
}
