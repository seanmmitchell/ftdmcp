using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FtdMcp.Host;

public static class ModPack
{
    private static readonly string[] Required = ["Ftd.dll", "Modding.dll", "Core.dll", "UnityEngine.CoreModule.dll",
        "UnityEngine.IMGUIModule.dll", "UnityEngine.InputLegacyModule.dll", "mscorlib.dll", "System.dll", "System.Core.dll"];

    private static IEnumerable<string> Locations(string? input)
    {
        if (!string.IsNullOrWhiteSpace(input)) { yield return input; yield break; }
        var configured = Environment.GetEnvironmentVariable("FTD_MANAGED");
        if (!string.IsNullOrWhiteSpace(configured)) yield return configured;
        var steam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        if (OperatingSystem.IsWindows())
        {
            try { steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", steam) as string ?? steam; }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        const string game = "steamapps/common/From The Depths";
        yield return Path.Combine(steam, game);
        var libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraries)) yield break;
        foreach (var line in File.ReadLines(libraries))
        {
            var match = Regex.Match(line, "\"path\"\\s+\"([^\"]+)\"");
            if (match.Success) yield return Path.Combine(match.Groups[1].Value.Replace(@"\\", @"\"), game);
        }
    }

    public static string FindManaged(string? input)
    {
        foreach (var location in Locations(input))
            foreach (var dir in new[] { location, Path.Combine(location, "From_The_Depths_Data", "Managed") })
                if (File.Exists(Path.Combine(dir, "Ftd.dll"))) return Path.GetFullPath(dir);
        throw new FileNotFoundException("Couldn't find Ftd.dll. Run ftdmcp pack \"path to From The Depths\" or set FTD_MANAGED to the game's Managed directory.");
    }

    private static string Source(string name)
    {
        using var input = typeof(ModPack).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource {name}");
        using var reader = new StreamReader(input);
        return reader.ReadToEnd();
    }

    public static byte[] Compile(IEnumerable<MetadataReference> references)
    {
        const string imports = """
            global using System;
            global using System.Collections.Generic;
            global using System.IO;
            global using System.Linq;
            global using System.Threading;
            global using System.Threading.Tasks;
            """;
        var files = typeof(ModPack).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Plugin/", StringComparison.Ordinal) && n.EndsWith(".cs", StringComparison.Ordinal))
            .Select(n => CSharpSyntaxTree.ParseText(Source(n), path: n))
            .Append(CSharpSyntaxTree.ParseText(imports));
        var compilation = CSharpCompilation.Create("FtdMcp.Mod", files, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release,
                nullableContextOptions: NullableContextOptions.Enable, deterministic: true));
        if (compilation.GetTypeByMetadataName("FtdMcp.Mod.Plugin") == null)
            throw new InvalidOperationException("No plugin entry point in source bundle.");
        using var buffer = new MemoryStream();
        var fleet = new ResourceDescription("fleet.json", () => typeof(ModPack).Assembly.GetManifestResourceStream("fleet.json")!, true);
        var revision = new ResourceDescription("FtdMcp.build", () => typeof(ModPack).Assembly.GetManifestResourceStream("FtdMcp.build")!, true);
        var result = compilation.Emit(buffer, manifestResources: [fleet, revision]);
        if (!result.Success)
            throw new InvalidOperationException("Game adapter compilation failed.\n" +
                string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)));
        return buffer.ToArray();
    }

    public static string Pack(string? location, string destination)
    {
        var managed = FindManaged(location);
        var missing = Required.Where(file => !File.Exists(Path.Combine(managed, file))).ToArray();
        if (missing.Length != 0) throw new FileNotFoundException("Missing game references: " + string.Join(", ", missing));
        Console.WriteLine("Compiling with references from " + managed);
        var refs = new List<MetadataReference>();
        foreach (var file in Directory.EnumerateFiles(managed, "*.dll").OrderBy(f => f, StringComparer.Ordinal))
        {
            try { refs.Add(MetadataReference.CreateFromFile(file)); }
            catch (BadImageFormatException) { } // Native plugins can live alongside managed libraries.
        }
        var bytes = Compile(refs);
        var path = Path.GetFullPath(destination);
        var manifest = JsonNode.Parse(Source("Plugin/plugin.json"))!;
        // The portable packer compiles Core and Mod into a single game assembly.
        manifest["filename"] = "FtdMcp.Mod.dll";
        var contents = new Dictionary<string,byte[]>
        {
            ["FtdMcp.Mod.dll"] = bytes,
            ["plugin.json"] = Encoding.UTF8.GetBytes(manifest.ToJsonString()),
            ["header.header"] = Encoding.UTF8.GetBytes(Source("Plugin/header.header"))
        };
        Directory.CreateDirectory(path);
        if (contents.Keys.Any(name => File.Exists(Path.Combine(path, name))))
            throw new IOException("A previous mod exists here. Choose a new output directory.");
        foreach (var file in contents)
        {
            using var output = new FileStream(Path.Combine(path, file.Key), FileMode.CreateNew, FileAccess.Write);
            output.Write(file.Value);
        }
        return path;
    }
}
