using System.Diagnostics;
using System.Text.Json;

namespace FtdMcp.Host;

public static class ModInstall
{
    private static readonly string[] Files = ["FtdMcp.Mod.dll", "header.header", "plugin.json"];

    public static void Run()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This installer requires Windows.");
        var player = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", "Brilliant Skies", "From_The_Depths");
        if (!Directory.Exists(Path.Combine(player, "Mods")))
            throw new DirectoryNotFoundException("Open the player folder from the game launcher and install the FtdMcp directory in Mods manually.");
        var source = Path.Combine(AppContext.BaseDirectory, "FtdMcp");
        Install(source, player, () => Process.GetProcessesByName("From_The_Depths").Length != 0,
            prepare: () => ModPack.Pack(null, source));
        Console.WriteLine("Installed in " + Path.Combine(player, "Mods", "FtdMcp"));
        Console.WriteLine("Start Designer. For voice, quit any previous listener and run .\\ftdmcp.exe --voice --speak from the companion folder.");
    }

    private static void VerifyPackage(string directory)
    {
        if (Files.Any(name => !File.Exists(Path.Combine(directory, name))))
            throw new IOException("Incomplete mod folder at " + directory);
        using var plugin = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "plugin.json")));
        using var header = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "header.header")));
        if (plugin.RootElement.GetProperty("name").GetString() != "FtdMcp" ||
            header.RootElement.GetProperty("ComponentId").GetProperty("Guid").GetString() != "482d184b-b0e1-4d16-aeca-153918bbbddd")
            throw new IOException("Unexpected mod identity at " + directory);
    }

    public static void Install(string source, string player, Func<bool> running, Action? prepare = null)
    {
        void CheckClosed()
        {
            if (running()) throw new IOException("From the Depths is open. Close it when ready, then run this installer again.");
        }
        CheckClosed();
        // Public archives ship the compiler, never the game's libraries. An
        // incomplete existing folder must fail verification rather than be overwritten.
        if (!Directory.Exists(source) && prepare != null)
        {
            prepare();
            CheckClosed();
        }
        VerifyPackage(source);
        var mods = Path.Combine(player, "Mods");
        var target = Path.Combine(mods, "FtdMcp");
        bool update = Directory.Exists(target);
        if (update) VerifyPackage(target);
        foreach (var path in new[] { mods, target }.Concat(Files.Select(file => Path.Combine(target, file))))
            if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Use manual installation for a linked Mods folder or file.");

        // Stage and back up outside Mods so the game can never discover a second copy of the plugin.
        var stage = Path.Combine(player, "FtdMcpBackups", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        foreach (var file in Files)
        {
            File.Copy(Path.Combine(source, file), Path.Combine(stage, file + ".new"));
            if (update) File.Copy(Path.Combine(target, file), Path.Combine(stage, file));
        }
        CheckClosed();
        Directory.CreateDirectory(target);
        var installed = new List<string>();
        try
        {
            foreach (var file in Files)
            {
                File.Move(Path.Combine(stage, file + ".new"), Path.Combine(target, file), overwrite: update);
                installed.Add(file);
            }
        }
        catch
        {
            foreach (var file in installed)
            {
                var path = Path.Combine(target, file);
                if (update) File.Copy(Path.Combine(stage, file), path, true);
                else File.Move(path, Path.Combine(stage, file + ".new"));
            }
            throw;
        }
        if (update) Console.WriteLine("Previous mod backed up in " + stage);
        else Directory.Delete(stage);
    }
}
