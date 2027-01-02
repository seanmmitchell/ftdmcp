using FtdMcp.Core;
using FtdMcp.Host;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Json;

// Explicit integration scenario. This only changes ships returned by its own spawn.
internal static class DesignerProof
{
    internal static async Task Run(bool demo)
    {
        var path=Environment.GetEnvironmentVariable("FTDMCP_TEST_EXE");
        var arguments=new List<string>();
        if (path==null) arguments.Add(typeof(BuilderTools).Assembly.Location);
        arguments.Add("mcp");
        if (demo) arguments.Add("--demo");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token=timeout.Token;
        var transport=new StdioClientTransport(new() { Command=path??"dotnet",Arguments=arguments });
        await using var client=await McpClient.CreateAsync(transport,cancellationToken:token);
        var options=new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.CamelCase };
        void Need(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }
        async Task<Reply> Call(string tool,object? input=null)
        {
            var args=JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(input??new{},options))!;
            var response=await client.CallToolAsync(tool,args,cancellationToken:token);
            var raw=((TextContentBlock)response.Content.Single()).Text!;
            Need(response.IsError!=true,raw);
            var reply=JsonSerializer.Deserialize<Reply>(raw)!;
            Console.WriteLine(tool+" | "+reply.Message);
            if (reply.Receipt is { } e) Console.WriteLine(JsonSerializer.Serialize(e));
            Need(reply.Ok,reply.Message);
            return reply;
        }

        async Task<Reply> Await(Reply reply,string status)
        {
            string operationId=reply.Receipt!.OperationId;
            for (int i=0;i<72 && reply.Receipt!.Status is "pending" or "preparing";i++)
            {
                await Task.Delay(250,token);
                reply=await Call("verify_edit",new { operationId });
            }
            Need(reply.Receipt!.Status==status,"Inspect operation "+operationId+" before continuing.");
            return reply;
        }
        var state=await Call("inspect_construct");
        Need(state.Protocol==LiveEdits.Protocol && state.PreviewId==null && state.PendingEdits?.Length is not >0,
            "Use the matched candidate in Designer and finish any outstanding previews.");
        var catalog=await client.CallToolAsync("list_schematics",cancellationToken:token);
        using var presets=JsonDocument.Parse(((TextContentBlock)catalog.Content[0]).Text!);
        Need(presets.RootElement.GetArrayLength()==Catalog.Designs.Count,"Unexpected preset count.");
        var plan=await Call("preview_fleet",new { state.Target, ships=new[] {
            new {designId="sleek-frigate",length=57},new {designId="sleek-frigate",length=67} } });
        var spawned=await Call("apply_build",new { plan.Target,plan.PreviewId });
        Need(spawned.Ships is {Length:2} && spawned.Ships.All(x=>!ShipNames.IsPreset(x.Name)) &&
            spawned.Ships[0].ShipId!=spawned.Ships[1].ShipId,"Spawn not certain. Never repeat a spawn automatically.");
        var pair=spawned.Ships!.OrderBy(s=>s.Blocks).ToArray();
        string shipId=pair[0].ShipId;
        async Task<int> Size(string id) => (await Call("inspect_ship",new {shipId=id})).Ships!.Single().Blocks;
        Console.WriteLine("Test ship "+shipId+" | Control "+pair[1].ShipId);
        await Task.Delay(demo?1:2000,token);
        int initial=await Size(shipId), control=await Size(pair[1].ShipId);
        await Call("search_blocks",new {query="40mm Twin AA Gun"});
        var mounts=await Call("find_mounts",new {shipId});
        var other=await Call("find_mounts",new {shipId=pair[1].ShipId});
        Need(mounts.Suggested?.Select(s=>s.Cell[2]).Order().SequenceEqual([-14,13])==true &&
             other.Suggested?.Select(s=>s.Cell[2]).Order().SequenceEqual([-16,15])==true,"Inspect actual mounting sites.");
        await Call("list_resources",new { shipId,operations=mounts.Suggested });
        await Call("inspect_systems",new { shipId });
        var cell=mounts.Suggested![0].Cell;
        await Call("inspect_region",new {shipId,cell});
        async Task<string> Apply(EditOp[] operations,bool confirmSession)
        {
            var operationId=Guid.NewGuid().ToString("N");
            var reviewed=await Await(await Call("preview_edit",new {shipId,operationId,operations}),"preview");
            Need(reviewed.Receipt!.Steps.All(s=>s.Status=="ready"),"A step did not pass preflight.");
            var command=new { shipId,operationId,reviewed.PreviewId,confirmSession };
            await Await(await Call("apply_edit",command),"verified");
            return operationId;
        }
        var single=await Apply([new EditOp { Key="test",Cell=cell,
            Block=demo?"metal":Deck.Materials["metal"].ToString() }],true);
        Need(await Size(shipId)==initial+1 && await Size(pair[1].ShipId)==control,"Unexpected ship change.");
        await Call("inspect_region",new {shipId,cell});
        await Await(await Call("undo_edit",new {shipId,originalId=single,operationId=Guid.NewGuid().ToString("N")}),"reversed");
        Need(await Size(shipId)==initial,"Original block count was not restored.");
        await Apply(mounts.Suggested,false);
        foreach (var m in mounts.Suggested) await Call("inspect_region",new {shipId,cell=m.Cell});
        await Call("inspect_systems",new {shipId});
        Need(await Size(shipId)==initial+2 && await Size(pair[1].ShipId)==control,"Final count mismatch.");
        await Call("cancel_preview",new {shipId,revoke=true});
        Console.WriteLine("PASS  "+(demo?"Offline protocol":"Designer")+" | Single placement, targeted undo, two mounts, control ship unchanged.");
    }
}
