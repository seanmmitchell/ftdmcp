using FtdMcp.Core;
using FtdMcp.Host;
using System.Text.Json;

internal static class EngineeringChecks
{
    internal static readonly string[] Tools = [
        "describe_block","design_brief","inspect_damage","assess_repair","restore_design","watch_ship","commission_ship",
        "configure_vehicle","fit_propulsion","inspect_geometry","fair_hull","move_assembly","mirror_edit","replace_assembly",
        "capture_assembly","list_assemblies","stamp_assembly"
    ];
    public static void Run()
    {
        void Check(bool ok,string reason) { if (!ok) throw new Exception(reason); }
        Check(Tools.All(LiveEdits.IsEngineering) && Tools.All(LiveEdits.IsLive),"missing route");
        Check(LiveEdits.Protocol==7,"protocol");
        var brief=new DesignBrief { VehicleProfile="surface_ship",MinimumPowerReservePercent=20,
            ClearCells=[[0,1,2]],PreserveSymmetry=true,PrimaryWeaponSlot=3,Limits=new(){ MaxPumps=1 } };
        brief.Validate();
        var op=new EditOp { Cell=[-2,1,2],Block="block",Color=4,Orientation="outward",AttachTo=[-1,1,2] };
        Check(brief.Obstructs(op,[[-1,1,2],[0,1,2]]),"passage footprint");
        Check(brief.Obstructs(new(){Grid=""},[[0,1,2]]),"empty grid alias must respect passage");
        Check(!brief.Obstructs(new(){Grid="1"},[[0,1,2]]),"main passage applied to child");
        Check(brief.Review([op]).Count()==1 && !brief.Review([op,new(){ Cell=[2,1,2] }]).Any(),"symmetry");
        Check(brief.Review([new(){Action="configure",Cell=[0,0,0],Settings=new(){["weaponSlotMask"]="4"}}]).Any(),"slot");
        using var s=new MemoryStream();
        Wire.Write(s,new Request { Brief=brief,Operations=[op],SnapshotId="reference" });
        s.Position=0;
        var request=Wire.Read<Request>(s);
        Check(request.Brief!.Limits!.MaxPumps==1 && request.Brief.ClearCells[0][2]==2 && request.SnapshotId=="reference","brief transfer");
        Check(request.Operations![0].AttachTo![0]==-1 && request.Operations[0].Orientation=="outward","orientation");
        foreach(var invalid in new DesignBrief[]{new(){RepairBots=-1},new(){VehicleProfile="invalid"},
            new(){MinimumPowerReservePercent=double.NaN},new(){TargetFreeboard=double.PositiveInfinity},
            new(){ClearCells=[[0]]},new(){Limits=new(){MinPadDiameter=4}}})
        {
            try {invalid.Validate();} catch(ArgumentException){continue;}
            throw new Exception("Accepted invalid brief.");
        }
        Check(EngineeringPolicy.Condition(false,false,0,0,true)=="edited_out","removal");
        Check(EngineeringPolicy.Condition(false,false,0,0,false)=="missing_unknown","unattributed removal");
        Check(EngineeringPolicy.Condition(true,false,300,300,false)=="destroyed","retained HP on dead radar");
        Check(EngineeringPolicy.Condition(true,true,5,30,false)=="damaged","damaged");
        Check(EngineeringPolicy.Condition(true,true,30,30,false)=="intact","intact");
        var current=new Dictionary<string,string>{{"a","1"},{"b","2"}};
        Check(EngineeringPolicy.Changes(null,current).Length==2 && EngineeringPolicy.Changes(current,current).Length==0,"watch");
        Check(EngineeringPolicy.Changes(new(){{"a","0"},{"b","2"}},current).Single()=="a","changed fields");
    }

    private sealed class PollingBridge(bool removal=false) : IBuilder
    {
        public int Calls;
        private string? selectionId;
        public Reply Send(Request r)
        {
            Calls++;
            bool initial=r.Action is "apply_edit" or "preview_edit";
            if (removal && Calls==1)
                selectionId=r.OperationId??throw new Exception("Missing stable selector ID on first request.");
            if (removal && Calls>1 && (r.Action!="verify_edit" || r.OperationId!=selectionId || r.Remove!=null))
                throw new Exception("Expected a poll using the original selection ID.");
            return new Reply { Protocol=LiveEdits.Protocol, Ok=true,
                PreviewId=removal?"preview":null, DataJson=removal && initial?"{\"check\":true}":null,
                EngineeringWarnings=initial?["low reserve"]:null,
                ActiveBrief=initial?new() { MinimumPowerReservePercent=20 }:null,
                Receipt=new() { OperationId=r.OperationId??"generated",
                    Status=removal?(initial?"preparing":"preview"):(initial?"pending":"verified") } };
        }
    }

    private sealed class TestBridge(Reply answer) : IBuilder
    {
        public Reply Send(Request r)=>answer;
    }

    private sealed class TimeoutBridge : IBuilder
    {
        public string? Sent;
        public Reply Send(Request r)
        {
            Sent=r.OperationId;
            return Reply.Fail("No reply from the FtD mod.");
        }
    }

    public static void PreviewTimeouts()
    {
        var transport=new TimeoutBridge();
        var tools=new BuilderTools(transport);
        var attempts=new HashSet<string>();
        foreach (bool guest in new[]{false,true})
        {
            var reply=JsonSerializer.Deserialize<Reply>(tools.PreviewEdit("copy",[new(){Cell=[0,0,0],Block="Alloy"}],requestHost:guest))!;
            if (reply.Ok || reply.Receipt!=null || string.IsNullOrEmpty(transport.Sent) ||
                !attempts.Add(transport.Sent) || reply.AttemptedOperationId!=transport.Sent ||
                !reply.Message.Contains(transport.Sent)) throw new Exception("Lost preview ID on timeout.");
        }
    }

    public static void Responses()
    {
        var poll=new PollingBridge();
        var result=JsonSerializer.Deserialize<Reply>(new BuilderTools(poll).ApplyEdit("ship","drive","preview"))!;
        if (poll.Calls!=2 || result.Receipt?.Status!="verified" || result.EngineeringWarnings?.Single()!="low reserve" ||
            result.ActiveBrief?.MinimumPowerReservePercent!=20) throw new Exception("Polling lost engineering review.");
        var bulk=new PollingBridge(true);
        using var ready=JsonDocument.Parse(new BuilderTools(bulk).PreviewEdit("ship",remove:new() { Cells=[[1,2,3]] }));
        var root=ready.RootElement;
        if (bulk.Calls!=2 || root.GetProperty("Receipt").GetProperty("Status").GetString()!="preview" ||
            !root.GetProperty("Data").GetProperty("check").GetBoolean() || root.GetProperty("PreviewId").GetString()!="preview" ||
            root.GetProperty("EngineeringWarnings")[0].GetString()!="low reserve") throw new Exception("Lost removal review.");
        var response=new Reply { Ok=true, Protocol=LiveEdits.Protocol,
            Receipt=new() { OperationId="sample", Status="verified",
                Steps=Enumerable.Range(0,80).Select(i=>new EditStep { Key="fit-"+i, Action="place",
                    Block="Metal block", Cell=[0,0,i], Status="verified", Reversible=false, Cost=0 }).ToArray() } };
        var tools=new BuilderTools(new TestBridge(response));
        var full=JsonSerializer.SerializeToUtf8Bytes(response);
        string compact=tools.VerifyEdit("sample").GetAwaiter().GetResult();
        int size=System.Text.Encoding.UTF8.GetByteCount(compact);
        Console.WriteLine($"80-step receipt bytes, default {full.Length} and compact {size}.");
        if (size>=full.Length || !compact.Contains("\"Reversible\":false") || !compact.Contains("\"Cost\":0") ||
            JsonSerializer.Serialize(JsonSerializer.Deserialize<Reply>(compact))!=JsonSerializer.Serialize(response))
            throw new Exception("Compact receipt lost data.");
        response.DataJson="""{"Nested":[null,0,false]}""";
        using var data=JsonDocument.Parse(tools.WatchShip("ship"));
        if (response.DataJson==null || data.RootElement.TryGetProperty("DataJson",out _) ||
            data.RootElement.GetProperty("Data").GetProperty("Nested")[0].ValueKind!=JsonValueKind.Null)
            throw new Exception("Native data did not round-trip.");
        foreach (var native in new[]{"null","false","[null,1,2.25]","\"a\\\"b\""})
        {
            response.DataJson=native;
            using var doc=JsonDocument.Parse(tools.WatchShip("ship"));
            if (doc.RootElement.GetProperty("Data").GetRawText()!=native)
                throw new Exception("Lost native JSON value "+native);
        }
        response.DataJson="true, \"Ok\":false";
        try { tools.WatchShip("ship"); throw new Exception("Invalid native data accepted."); }
        catch (JsonException) { }
    }
}
