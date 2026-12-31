using System.Diagnostics;
using System.Text.Json;
using FtdMcp.Host;

internal static class SharedHostChecks
{
    private sealed class Client : IDisposable
    {
        private readonly Process process;
        private int id;
        public Client()
        {
            var exe=Environment.GetEnvironmentVariable("FTDMCP_TEST_EXE");
            var start=new ProcessStartInfo(exe??"dotnet")
            {
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                CreateNoWindow=true,UseShellExecute=false
            };
            if (exe==null) start.ArgumentList.Add(typeof(BuilderTools).Assembly.Location);
            foreach (var arg in new[]{"mcp","--shared","--demo"}) start.ArgumentList.Add(arg);
            start.Environment["FTDMCP_IDLE_SECONDS"]="5";
            process=Process.Start(start)!;
        }

        public async Task<int> Initialize(string[] expected)
        {
            var diagnostic=await process.StandardError.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (diagnostic==null || !diagnostic.StartsWith("FtD MCP shared host ") ||
                !int.TryParse(diagnostic.Split(' ')[^1],out var pid))
                throw new Exception("Shared worker unavailable. "+diagnostic);
            await Call("initialize",new {protocolVersion="2025-06-18",capabilities=new {},clientInfo=new {name="test",version="1"}});
            process.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            var tools=await Call("tools/list",new {});
            if (!tools.GetProperty("tools").EnumerateArray().Select(t=>t.GetProperty("name").GetString()).Order()
                .SequenceEqual(expected)) throw new Exception("Shared discovery differs from stdio.");
            var guide=await Call("resources/read",new {uri="ftdmcp://guides/ftd-builder"});
            if (guide.GetProperty("contents")[0].GetProperty("text").GetString()!=BuilderGuide.Read())
                throw new Exception("Shared resources differ from stdio.");
            var startup=await Call("tools/call",new {name="startup_check",arguments=new {}});
            StartupChecks.Ready(startup.GetProperty("structuredContent"),expected.Length);
            return pid;
        }

        private async Task<JsonElement> Call(string method,object parameters)
        {
            process.StandardInput.WriteLine(JsonSerializer.Serialize(new {jsonrpc="2.0",id=++id,method,@params=parameters}));
            var line=await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var reply=JsonSerializer.Deserialize<JsonElement>(line??throw new Exception("Shared server closed."));
            if (reply.GetProperty("id").GetInt32()!=id || !reply.TryGetProperty("result",out var result))
                throw new Exception("Unexpected shared response. "+line);
            return result;
        }

        public async Task Inspect(string name)
        {
            var result=await Call("tools/call",new {name,arguments=new {}});
            var summary=result.GetProperty("structuredContent");
            if (!summary.GetProperty("ok").GetBoolean() || summary.GetProperty("tool").GetString()!=name)
                throw new Exception("Shared requests crossed streams or lost their response filter.");
        }

        public void Close()
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(5000) || process.ExitCode!=0) throw new Exception("Shared relay failed to exit.");
        }

        // A client can wait for its streams to end as well as for the process.
        public async Task CloseStreams()
        {
            Close();
            await Task.WhenAll(process.StandardOutput.ReadToEndAsync(),process.StandardError.ReadToEndAsync())
                .WaitAsync(TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            if (!process.HasExited) process.Kill();
            process.Dispose();
        }
    }

    public static async Task Run(string[] expected)
    {
        using var a=new Client();
        using var b=new Client();
        var ids=await Task.WhenAll(a.Initialize(expected),b.Initialize(expected));
        if (ids[0]!=ids[1]) throw new Exception("Concurrent cold start launched two workers.");
        using var worker=Process.GetProcessById(ids[0]);
        await Task.WhenAll(a.Inspect("inspect_construct"),b.Inspect("search_blocks"));
        a.Close();
        await Task.Delay(5400);
        await b.Inspect("inspect_construct");
        b.Close();

        // Reconnect during the grace period. Its original shutdown deadline must be cancelled.
        using (var returning=new Client())
        {
            if (await returning.Initialize(expected)!=worker.Id)
                throw new Exception("Worker did not survive its idle grace period.");
            await Task.Delay(5400);
            await returning.Inspect("search_blocks");
            // Disposing without an orderly stdin close also needs to start a fresh countdown.
        }
        if (!worker.WaitForExit(10000)) throw new Exception("Worker survived its idle deadline.");
        using var c=new Client();
        using var restarted=Process.GetProcessById(await c.Initialize(expected));
        await c.Inspect("search_blocks");
        // The client that started the worker must be free to leave while another stays connected.
        using var d=new Client();
        if (await d.Initialize(expected)!=restarted.Id) throw new Exception("Second client started another worker.");
        await c.CloseStreams();
        await d.Inspect("search_blocks");
        d.Close();
        if (!restarted.WaitForExit(10000)) throw new Exception("Restarted worker did not shut down.");
    }
}
