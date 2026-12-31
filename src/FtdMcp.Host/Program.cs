using FtdMcp.Core;
using FtdMcp.Host;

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
// Windows can rename a running single-file bundle. .NET may still need to
// reopen that path for a dependency at its original offset after discovery.
using var bundle = OperatingSystem.IsWindows() && Environment.ProcessPath is string path &&
    !string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
    ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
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
if (args.Contains("--help") || args.Any(arg => arg is not ("mcp" or "--http" or "--demo" or "--voice" or "--speak")))
{
    Console.WriteLine("ftdmcp [--demo] [--voice] [--speak]   |   ftdmcp mcp [--http | --shared] [--demo]");
    Console.WriteLine("ftdmcp pack [game-directory [output-directory]]");
    Console.WriteLine("ftdmcp install   |   Install this release's mod after the game is closed");
    Console.WriteLine("ftdmcp --version");
    return;
}
IBuilder bridge = args.Contains("--demo") ? new DemoClient() : new LocalClient();
if (args.Contains("--http") || args.Contains("mcp"))
{
    await McpHost.RunAsync(bridge, args.Contains("--http"));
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
