using System.Reflection;
using System.Text.Json;
using FtdMcp.Core;
using FtdMcp.Host;
using ModelContextProtocol.Protocol;

internal static partial class SelectionChecks
{
    public static void VolumeSearch()
    {
        var random=new Random(92);
        var cells=new char[9,8,7];
        char Read(int x,int y,int z,bool outside)=>cells[x+1,y+1,z+1];
        foreach (int sample in Enumerable.Range(0,16))
        {
            for (int z=0;z<7;z++)
            for (int y=0;y<8;y++)
            for (int x=0;x<9;x++)
                cells[x,y,z]=sample==0?'.':"........#@x!*"[random.Next(13)];
            var map=new RegionVolume([0,0,0],[6,5,4],Read);
            foreach (var support in new[]{"none","below","any"})
            foreach (var size in new int[][] { [1,1,1],[3,2,4],[2,1,2],[7,6,5],[8,1,1] })
            {
                var actual=map.Find(size,support);
                int index=0,count=0;
                for (int z=0;z<5;z++)
                for (int y=0;y<6;y++)
                for (int x=0;x<7;x++)
                {
                    bool clear=x+size[0]<=7 && y+size[1]<=6 && z+size[2]<=5;
                    bool touches=support=="none";
                    for (int k=z;clear && k<z+size[2];k++)
                    for (int j=y;clear && j<y+size[1];j++)
                    for (int i=x;clear && i<x+size[0];i++)
                    {
                        clear=Read(i,j,k,false)=='.';
                        touches|=Read(i,j-1,k,false)=='#' || support=="any" &&
                            (Read(i,j+1,k,false)=='#' || Read(i-1,j,k,false)=='#' || Read(i+1,j,k,false)=='#' ||
                             Read(i,j,k-1,false)=='#' || Read(i,j,k+1,false)=='#');
                    }
                    Require(actual.Mask[index++]==(clear && touches?'1':'0'),"fit at "+(x,y,z)+" "+support);
                    if (clear && touches) count++;
                }
                Require(actual.Count==count && actual.Sample.Length==Math.Min(count,8),"fit total");
            }
        }
        var skinny=new RegionVolume([-4096,0,0],[4095,0,0],(x,y,z,outer)=>outer && y<0?'#':'.');
        Require(skinny.Find([8192,1,1],"below").Sample.Single().SequenceEqual([-4096,0,0]),"boundary support");
    }

    // Only the game is retained between calls. Recreate the host and round-trip
    // the bridge payload to exercise frozen reads without a client-side cache.
    private sealed class MapClient(Func<Request,Reply> read) : IBuilder
    {
        public Reply Send(Request request)
        {
            using var stream=new MemoryStream();
            Wire.Write(stream,request);
            stream.Position=0;
            var reply=read(Wire.Read<Request>(stream));
            reply.Protocol=LiveEdits.Protocol;
            stream.SetLength(0);
            Wire.Write(stream,reply);
            stream.Position=0;
            return Wire.Read<Reply>(stream);
        }
    }

    internal static void RegionMaps(Assembly native,Assembly mod)
    {
        var fixture=native.GetType("RemovalFixture",true)!;
        object Ship()=>fixture.GetMethod("Beams")!.Invoke(null,null)!;
        var ship=Ship();
        var type=mod.GetType("FtdMcp.Mod.VesselInspector",true)!;
        var inspector=Activator.CreateInstance(type)!;
        var requestType=mod.GetType("FtdMcp.Core.Request",true)!;
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        Reply Read(Request request)
        {
            try
            {
                var input=JsonSerializer.Deserialize(JsonSerializer.Serialize(request),requestType);
                var result=type.GetMethod("Read")!.Invoke(inspector,[ship,input]);
                return JsonSerializer.Deserialize<Reply>(JsonSerializer.Serialize(result))!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException invalid)
            { return Reply.Fail(invalid.Message); }
        }
        BuilderTools Client()=>new(new MapClient(Read));
        JsonElement Data(string text)
        {
            var root=JsonSerializer.Deserialize<JsonElement>(text);
            Require(root.GetProperty("Ok").GetBoolean(),root.GetProperty("Message").GetString()!);
            return root.GetProperty("Data");
        }
        void Reject(string text)=>Require(!JsonSerializer.Deserialize<Reply>(text)!.Ok,"accepted invalid region read");
        string Id(JsonElement data)=>data.GetProperty("SnapshotId").GetString()!;
        int[] lo=[0,0,0],hi=[95,19,1];
        var detailed=new string('.',3840).ToCharArray();
        var page=new Request { Action="inspect_region",ShipId="ship",Min=lo,Max=hi,Detail="full" };
        int calls=0,bytes=0;
        while (true)
        {
            var reply=Read(page);
            Require(reply.Ok,reply.Message);
            calls++;
            bytes+=McpBytes("inspect_region",reply);
            var data=JsonSerializer.Deserialize<JsonElement>(reply.DataJson!);
            foreach (var block in data.GetProperty("Blocks").EnumerateArray())
                foreach (var cell in block.GetProperty("Occupied").EnumerateArray())
                    detailed[cell[0].GetInt32()+96*(cell[1].GetInt32()+20*cell[2].GetInt32())]='#';
            if (reply.NextOffset==null) break;
            page.Offset=reply.NextOffset.Value;
            page.PageToken=data.GetProperty("PageToken").GetString();
        }
        var text=Client().InspectRegion("ship",lo,hi,mode:"map");
        var map=Data(text);
        var id=Id(map);
        var response=ClientContract.Report("inspect_region",new CallToolResult { Content=[new TextContentBlock {Text=text}] });
        int compact=JsonSerializer.SerializeToUtf8Bytes(response,JsonSerializerOptions.Web).Length;
        Require(response.StructuredContent!.Value.GetProperty("snapshotId").GetString()==id &&
            map.GetProperty("Occupancy").GetString()==new string(detailed) && map.GetProperty("Occupied").GetInt32()==1920 &&
            calls==20 && compact*10<bytes,"detailed and compact occupancy differ");
        Console.WriteLine($"480 beams, detailed vs map: {calls}/1 calls and {bytes}/{compact} MCP response bytes.");
        string Open(string mode="reopen")=>Client().InspectRegion("ship",snapshotId:id,mode:mode);
        var first=Client().InspectRegion("ship",snapshotId:id,fields:["guid","size","expectedBlock"]);
        var columns=Data(first).GetProperty("Columns");
        Require(columns.GetProperty("size")[0].GetInt32()==4 && columns.GetProperty("cell").GetArrayLength()==256 &&
            !columns.TryGetProperty("name",out _) && JsonSerializer.Deserialize<Reply>(first)!.NextOffset==256,"column selection");
        var rest=Data(Client().InspectRegion("ship",snapshotId:id,fields:["size"],offset:256));
        Require(rest.GetProperty("Columns").GetProperty("cell").GetArrayLength()==224,"frozen page");
        var clipped=Data(Client().InspectRegion("ship",[1,0,0],[2,0,0],fields:["clipped"],fit:[1,1,1]));
        Require(clipped.GetProperty("Occupancy").GetString()=="##" && clipped.GetProperty("FitCount").GetInt32()==0 &&
            clipped.GetProperty("Columns").GetProperty("clipped")[0].GetBoolean(),"clipped beam");
        var child=Data(Client().InspectRegion("ship",[0,0,0],[1,0,0],grid:"42",mode:"map"));
        Require(Data(Client().InspectRegion("ship",snapshotId:Id(child))).GetProperty("Occupancy").GetString()=="#.","child map");
        Reject(Client().InspectRegion("ship",snapshotId:Id(child),grid:"main"));
        Reject(Client().InspectRegion("other",snapshotId:id));
        Reject(Client().InspectRegion("ship",snapshotId:id,fit:[0,1,1]));
        Reject(Client().InspectRegion("ship",snapshotId:id,fields:["settings"]));
        Reject(Client().InspectRegion("ship",lo,hi,mode:"map",query:"metal"));
        Reject(Client().InspectRegion("ship",lo,hi,snapshotId:id));
        var clear=Data(Client().InspectRegion("ship",[0,20,0],[16,27,16],fit:[3,2,4],support:"below"));
        Require(clear.GetProperty("FitCount").GetInt32()==15,"17x8x17 exterior support");
        var reserved=Read(new() { Action="region_map",Plan="map",ShipId="ship",Brief=new(){ ClearCells=[[1,20,0]] },
            Min=[0,20,0],Max=[2,20,0],Fit=[2,1,1] });
        Require(JsonSerializer.Deserialize<JsonElement>(reserved.DataJson!).GetProperty("FitCount").GetInt32()==0,"reserved passage");
        Require(Data(Open("compare")).GetProperty("Revision").GetString()==map.GetProperty("Revision").GetString(),"stable revision");
        fixture.GetMethod("Substitute")!.Invoke(null,[ship]);
        var editor=mod.GetType("FtdMcp.Mod.NativeEditor",true)!;
        var remove=JsonSerializer.Deserialize(JsonSerializer.Serialize(new EditOp {
            Key="remove",Action="remove",Cell=[0,0,0],ExpectedBlock=columns.GetProperty("expectedBlock")[0].GetString()
        }),mod.GetType("FtdMcp.Core.EditOp",true)!)!;
        var check=editor.GetMethod("Check")!.Invoke(Activator.CreateInstance(editor),[ship,remove,"plan/remove",0d]);
        var result=JsonSerializer.Deserialize<EditStep>(JsonSerializer.Serialize(check))!;
        Require(result.Status=="invalid" && result.Message.Contains("block or its state changed"),
            "a saved target passed native preflight after replacement");
        var gone=fixture.GetMethod("At")!.Invoke(null,[ship,8,0])!;
        fixture.GetMethod("Damage")!.Invoke(null,[ship]);
        type.GetMethod("InvalidateRegionPages",flags)!.Invoke(inspector,null);
        var changed=Data(Open("compare"));
        var delta=changed.GetProperty("Delta");
        Require(delta.GetProperty("Changed").GetArrayLength()==2 && delta.GetProperty("Removed")[0][0].GetInt32()==8 &&
            changed.GetProperty("Occupancy").GetString()!.StartsWith("####xxxx....") &&
            changed.GetProperty("Revision").GetString()!=map.GetProperty("Revision").GetString(),"changed or removed roots");
        Require(Data(Open()).GetProperty("Occupancy").GetString()==new string(detailed),"frozen map changed");
        var live=Data(Client().InspectRegion("ship",snapshotId:Id(changed),fields:["expectedBlock"]));
        Require(live.GetProperty("Columns").GetProperty("expectedBlock")[0].GetString()!=
            columns.GetProperty("expectedBlock")[0].GetString(),"replaced root retained old edit identity");
        var basics=ship.GetType().GetField("AllBasicsRestricted")!.GetValue(ship)!;
        var blocks=(System.Collections.IDictionary)basics.GetType().GetField("Cells")!.GetValue(basics)!;
        gone.GetType().GetField("IsDeleted")!.SetValue(gone,false);
        foreach (var point in (Array)gone.GetType().GetField("LocalPositions")!.GetValue(gone)!)
            blocks.Add(point!,gone);
        var added=Data(Client().InspectRegion("ship",mode:"compare",snapshotId:Id(changed)));
        Require(added.GetProperty("Delta").GetProperty("Added")[0][0].GetInt32()==8,"restored beam missing");
        var cache=(System.Collections.IList)type.GetField("regionMaps",flags)!.GetValue(inspector)!;
        var oldest=cache[0]!;
        oldest.GetType().GetField("Expires")!.SetValue(oldest,DateTimeOffset.UtcNow.AddMinutes(-1));
        Reject(Open());
        string Capture()=>Id(Data(Client().InspectRegion("ship",cell:[0,0,0],mode:"map")));
        id=Capture();
        for(int i=0;i<8;i++) Capture();
        Require(cache.Count==8,"unbounded snapshot history");
        Reject(Open());
        id=Capture();
        type.GetMethod("BindSelections",flags)!.Invoke(inspector,["other"]);
        Reject(Open());
        id=Capture();
        ship=Ship();
        Reject(Open());
        id=Capture();
        type.GetMethod("Reset")!.Invoke(inspector,null);
        Reject(Open());
    }
}
