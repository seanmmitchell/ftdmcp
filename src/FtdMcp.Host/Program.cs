using FtdMcp.Core;
using FtdMcp.Host;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

if (args.Contains("--shared") || args.Contains("--shared-worker"))
{
    if (args is not (["mcp","--shared"] or ["mcp","--shared","--demo"] or
                     ["mcp","--shared-worker"] or ["mcp","--shared-worker","--demo"]))
    {
        Console.Error.WriteLine("Use ftdmcp mcp --shared [--demo].");
        Environment.ExitCode=1;
        return;
    }
    try { await SharedHost.Run(args[1]=="--shared-worker",args.Length==3); }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode=1; }
    return;
}
// Keep the standalone server and its framework dependencies out of the relay startup path.
await RunStandalone(args);
static async Task RunStandalone(string[] args)
{
    if (args is ["--version"])
    {
        Console.WriteLine(LiveOptions.BuildId);
        return;
    }
    if (args is ["install"])
    {
        try { ModInstall.Run(); }
        catch (Exception e) { Console.Error.WriteLine(e.Message); Environment.ExitCode = 1; }
        return;
    }
    if (args.FirstOrDefault() == "pack" && args.Length <= 3)
    {
        try
        {
            var output = ModPack.Pack(args.ElementAtOrDefault(1), args.ElementAtOrDefault(2) ?? "FtdMcp");
            Console.WriteLine($"Mod built at {output}. Copy this folder into your FtD player folder's Mods directory and restart the game.");
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); Environment.ExitCode = 1; }
        return;
    }
    if (args.Contains("--help") || args.Any(arg => arg is not ("mcp" or "--http" or "--demo" or "--voice" or "--speak")))
    {
        Console.WriteLine("ftdmcp [--demo] [--voice] [--speak]   |   ftdmcp mcp [--http | --shared] [--demo]");
        Console.WriteLine("ftdmcp pack [game-directory [output-directory]]");
        Console.WriteLine("ftdmcp install   |   Install this release's mod after the game is closed");
        Console.WriteLine("ftdmcp --version");
        return;
    }
    IBuilder bridge = args.Contains("--demo") ? new DemoClient() : new LocalClient();
    if (args.Contains("--http"))
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(System.Net.IPAddress.Loopback, 26865));
        builder.Services.AddSingleton(bridge);
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<BuilderTools>().WithBuilderContract();
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Host.Host is not ("127.0.0.1" or "localhost") || context.Request.Headers.ContainsKey("Origin"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next();
        });
        app.MapMcp("/mcp");
        await app.RunAsync();
        return;
    }
    if (args.Contains("mcp"))
    {
        var server = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        server.Logging.AddConsole(c => c.LogToStandardErrorThreshold = LogLevel.Trace);
        server.Services.AddSingleton(bridge);
        server.Services.AddMcpServer().WithStdioServerTransport().WithTools<BuilderTools>().WithBuilderContract();
        await server.Build().RunAsync();
        return;
    }

    Console.WriteLine(bridge is DemoClient ? "FtD MCP | offline demo" : "FtD MCP | local Designer");
    Console.WriteLine("Build a new sleek cruiser   |   make it wider   |   make it longer   |   build it");
    Console.WriteLine("deck 4 by 3 metal   |   make it two metres   |   build it   |   cancel   |   undo   |   inspect   |   quit");
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    var console = new BuilderConsole(bridge);
    if (args.Contains("--voice"))
    {
        _ = Task.Run(() =>
        {
            if (OperatingSystem.IsWindows()) Voice.Listen(console, args.Contains("--speak"), stop.Token);
            else Console.Error.WriteLine("Voice requires Windows with an English speech recognizer.");
        });
    }
    console.Run("inspect");
    try
    {
        while (!stop.IsCancellationRequested)
        {
            var line = await Task.Run(Console.ReadLine).WaitAsync(stop.Token);
            if (line == null || line.Trim() is "exit" or "quit") break;
            if (line.Trim().Length != 0) console.Run(line);
        }
    }
    catch (OperationCanceledException) { }
    finally { stop.Cancel(); }
}
