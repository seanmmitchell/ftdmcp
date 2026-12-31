using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FtdMcp.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

internal static class SharedHost
{
    private const PipeOptions Options=PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    public static async Task Run(bool worker,bool demo)
    {
        var idle=Environment.GetEnvironmentVariable("FTDMCP_IDLE_SECONDS")??"60";
        if (!int.TryParse(idle,out int seconds) || seconds is <1 or >86400)
            throw new ArgumentException("FTDMCP_IDLE_SECONDS must be between 1 and 86400.");
        // Separate copies, rebuilt binaries, user profiles and demo boards must never mix.
        // Windows also refuses current-user pipes between elevated and normal processes.
        var identity=string.Join('|',Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            AppContext.BaseDirectory,typeof(SharedHost).Module.ModuleVersionId,demo,seconds,
            Environment.IsPrivilegedProcess);
        var name="ftdmcp-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
        if (worker) await Listen(name,demo,TimeSpan.FromSeconds(seconds));
        else await Relay(name,demo);
    }

    private static void StartWorker(bool demo)
    {
        var start=new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute=false,CreateNoWindow=true,
            // The worker outlives the first chat. Do not keep that chat's project folder in use.
            WorkingDirectory=AppContext.BaseDirectory,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        start.ArgumentList.Add("mcp");
        start.ArgumentList.Add("--shared-worker");
        if (demo) start.ArgumentList.Add("--demo");
        // Windows passes every inheritable handle to a child, even with redirected stdio. The worker would
        // hold this client's streams open after the relay exits, and the client could wait on them forever.
        if (OperatingSystem.IsWindows())
            foreach (int id in new[]{-10,-11,-12}) SetHandleInformation(GetStdHandle(id),1,0);
        using var child=Process.Start(start)!;
        child.StandardInput.Close();
        child.StandardOutput.Close();
        child.StandardError.Close();
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle,uint mask,uint flags);

    private static NamedPipeClientStream Connect(string name,bool demo)
    {
        // Serialize cold starts. Only retry before handing any MCP bytes to a worker.
        using var gate=new Mutex(false,name+"-startup");
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(15))) throw new TimeoutException("Shared host startup timed out.");
        }
        catch (AbandonedMutexException) { }
        try
        {
            var timer=Stopwatch.StartNew();
            bool started=false;
            while (timer.Elapsed.TotalSeconds<10)
            {
                var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,Options);
                try
                {
                    pipe.Connect(150);
                    var bytes=new byte[4];
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    pipe.ReadExactlyAsync(bytes,timeout.Token).AsTask().GetAwaiter().GetResult();
                    Console.Error.WriteLine($"FtD MCP shared host {BitConverter.ToInt32(bytes)}");
                    return pipe;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException)
                {
                    pipe.Dispose();
                    if (!started) { StartWorker(demo); started=true; }
                }
                catch { pipe.Dispose(); throw; }
            }
            throw new TimeoutException("Could not connect to the shared host. Check the installation or use ftdmcp mcp.");
        }
        finally { gate.ReleaseMutex(); }
    }

    private static async Task Relay(string name,bool demo)
    {
        using var pipe=Connect(name,demo);
        // Console input can block synchronously even on an async read. Leave it on a
        // background thread so worker failure also ends this connection promptly.
        var input=Task.Run(()=>Console.OpenStandardInput().CopyToAsync(pipe,16384));
        var output=pipe.CopyToAsync(Console.OpenStandardOutput(),16384);
        var completed=await Task.WhenAny(input,output);
        await completed;
        if (completed==output)
            throw new IOException("Shared worker disconnected. Reconnect and verify any outstanding operation before retrying.");
    }

    private static async Task Listen(string name,bool demo,TimeSpan idle)
    {
        var services=new ServiceCollection();
        services.AddSingleton<IBuilder>(demo?new DemoClient():new LocalClient());
        services.AddMcpServer().WithTools<BuilderTools>().WithBuilderContract();
        await using var provider=services.BuildServiceProvider();
        var options=provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
        var clients=new HashSet<Task>();
        bool first=true;
        while (true)
        {
            var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,Options | (first?PipeOptions.FirstPipeInstance:0));
            first=false;
            using var timeout=new CancellationTokenSource();
            if (clients.Count==0) timeout.CancelAfter(idle);
            var accept=pipe.WaitForConnectionAsync(timeout.Token);
            while (!accept.IsCompleted && clients.Count>0)
            {
                var done=await Task.WhenAny(clients.Append(accept));
                if (clients.Remove(done) && clients.Count==0) timeout.CancelAfter(idle);
            }
            try { await accept; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                pipe.Dispose();
                return;
            }
            catch (IOException)
            {
                // This relay left before the connection completed. Other chats still need the worker.
                pipe.Dispose();
                continue;
            }
            clients.Add(Serve(pipe,options,provider));
        }
    }

    private static async Task Serve(NamedPipeServerStream pipe,McpServerOptions options,IServiceProvider services)
    {
        using (pipe)
        {
            try
            {
                await pipe.WriteAsync(BitConverter.GetBytes(Environment.ProcessId));
                await using var transport=new StreamServerTransport(pipe,pipe);
                await using var server=McpServer.Create(transport,options,serviceProvider:services);
                await server.RunAsync();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }
}
