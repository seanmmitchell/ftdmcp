using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FtdMcp.Core;
using FtdMcp.Host;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

internal static class StartupChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static Request Probe() => new() { Action = "startup", Protocol = LiveEdits.Protocol };

    // The real MCP transports run in a child process. Only the game side is
    // scripted, so the tests cannot accidentally connect to a player's game.
    internal sealed class Fixture : IBuilder
    {
        private readonly LocalClient offline = new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        private int step;
        private readonly WaitChecks.Bridge waits=new();

        public Reply Send(Request request)
        {
            if (request.Action=="verify_edit") return waits.Send(request);
            Require(request.Action == "startup" && request.Protocol == LiveEdits.Protocol, "Unexpected bridge call");
            int state = step++ % 8;
            if (state == 0) return offline.Send(request);
            if (state == 5) return Reply.Success("private-player");
            var game = new DemoDesigner(new DemoBoard(), "private-player") { Active = state != 1 };
            var reply = new EditSession(game).Execute(request);
            reply.Target = reply.Message = reply.Marker = "private-player";
            reply.Options = new() { Warning = "private-player" };
            // Same release label and protocol, including a catalog edit that keeps its size.
            if (state == 2) reply.ModInfo!.PresetCount++;
            if (state == 3) reply.ModInfo!.CatalogRevision = new string('a', 64);
            if (state == 4) reply.ModInfo!.BuildRevision = new string('b', 64);
            if (state == 6) reply.Ok = false;
            return reply;
        }
    }

    internal static void Ready(JsonElement report, int toolCount)
    {
        Require(report.GetProperty("status").GetString() == "ready" && report.GetProperty("matched").GetBoolean() &&
            report.GetProperty("advertisedTools").GetInt32() == toolCount, "Ready build and discovery disagree");
        var features=report.GetProperty("companionFeatures").EnumerateArray().Select(f=>f.GetString()).ToArray();
        Require(features.Contains("reusableSelections") && features.Contains("resultDetail") && features.Contains("regionMaps") &&
            features.Contains("wholeObjects") && features.Contains("savedPlans"),
            "Startup omitted selection and detail capabilities");
        Require(report.GetProperty("expectedProtocol").GetInt32() == LiveEdits.Protocol &&
            report.GetProperty("modProtocol").GetInt32() == LiveEdits.Protocol, "Protocol mismatch");
        foreach (var side in new[] { "companion", "mod" })
        {
            Require(Guid.TryParseExact(report.GetProperty(side+"Fingerprint").GetString(),"N", out _) &&
                report.GetProperty(side+"BuildRevision").GetString()?.Length == 64 &&
                report.GetProperty(side+"CatalogRevision").GetString()?.Length == 64 &&
                report.GetProperty(side+"PresetCount").GetInt32() == Catalog.Designs.Count, "Missing build identity");
        }
    }

    internal static void Contract()
    {
        var game = new DemoDesigner(new DemoBoard(), "private-player");
        var session = new EditSession(game);
        var preview = session.Execute(new Request { Action="preview", Target=game.Target, Length=4, Width=1 });
        game.Active = false;
        var check = session.Execute(Probe());
        Require(preview.PreviewId != null && session.PreviewId == preview.PreviewId &&
            check.DesignerAvailable == false && check.PreviewId == null, "Startup modified or exposed a preview");
        check.ModBuild = check.ModVersion = check.ModInfo!.Fingerprint = "private-player";
        var result = new BuilderTools(new FixedBridge(check)).CheckStartup();
        Require(!result.StructuredContent!.Value.GetRawText().Contains("private-player") &&
            result.StructuredContent.Value.GetProperty("status").GetString() == "unverified", "Unsafe peer metadata");
        Require(session.Execute(Probe()).ModInfo!.Fingerprint != "private-player", "Shared build identity mutated");
        var old = new Reply { ModBuild=LiveOptions.BuildId, ModVersion=LiveOptions.Version, Protocol=LiveEdits.Protocol };
        var legacy = new BuilderTools(new FixedBridge(old)).CheckStartup().StructuredContent!.Value;
        Require(legacy.GetProperty("matched").ValueKind == JsonValueKind.Null &&
            legacy.GetProperty("status").GetString() == "unverified", "Legacy peer reported as matched");
        old.Protocol--;
        var mismatch = new BuilderTools(new FixedBridge(old)).CheckStartup().StructuredContent!.Value;
        Require(mismatch.GetProperty("status").GetString() == "incompatible" &&
            !mismatch.GetProperty("matched").GetBoolean(), "Protocol mismatch hidden by missing metadata");

        var rejected = session.Execute(new Request { Action="edit_status", Protocol=LiveEdits.Protocol-1 });
        Require(!rejected.Ok && rejected.Protocol == LiveEdits.Protocol,
            "Protocol rejection omitted the actual mod protocol");
        var peer = session.Execute(Probe());
        peer.Protocol--;
        var text = new BuilderTools(new FixedBridge(peer)).EditStatus();
        var status = ClientContract.Report("edit_status", new CallToolResult {
            Content = [new TextContentBlock { Text=text }]
        });
        var compatibility = status.StructuredContent!.Value.GetProperty("compatibility");
        Require(status.IsError == true && compatibility.GetProperty("status").GetString() == "incompatible" &&
            compatibility.GetProperty("modProtocol").GetInt32() == peer.Protocol &&
            compatibility.GetProperty("modFingerprint").GetString() == peer.ModInfo!.Fingerprint,
            "edit_status lost the responding mod on a protocol mismatch");
    }

    private sealed class FixedBridge(Reply reply) : IBuilder
    {
        public Reply Send(Request request) => reply;
    }

    internal static async Task Stdio()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int i=0; i<2; i++)
        {
            var transport = new StdioClientTransport(new() {
                Command="dotnet", Arguments=[typeof(StartupChecks).Assembly.Location, "--startup-fixture", "stdio"]
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken:timeout.Token);
            await Sequence(client, timeout.Token);
        }
    }

    internal static async Task Sequence(McpClient client, CancellationToken ct)
    {
        var tools = await client.ListToolsAsync(cancellationToken:ct);
        await WaitChecks.Sequence(client,ct);
        Require(tools.Single(t=>t.Name=="list_schematics").Description?.StartsWith($"List {Catalog.Designs.Count} ") == true,
            "Wrong discovery count");
        foreach (var expected in new[] { "bridge_unreachable", "designer_unavailable", "incompatible",
                     "incompatible", "incompatible", "unverified", "unverified", "ready" })
        {
            var result = await client.CallToolAsync("startup_check", cancellationToken:ct);
            var report = result.StructuredContent!.Value;
            var text = ((TextContentBlock)result.Content.Single()).Text!;
            using var document = JsonDocument.Parse(text);
            Require(!text.Contains("private-player") && JsonElement.DeepEquals(document.RootElement,report),
                "Sensitive data or conflicting startup reports");
            Require(report.GetProperty("status").GetString() == expected &&
                !string.IsNullOrWhiteSpace(report.GetProperty("nextAction").GetString()), "Expected " + expected);
            Require(report.GetProperty("bridgeReachable").GetBoolean() == (expected != "bridge_unreachable"),
                "Response availability confused with verification");
            if (expected == "bridge_unreachable")
            {
                foreach (var key in new[] { "modBuild", "modProtocol", "modFingerprint", "modCatalogRevision",
                            "modPresetCount", "matched", "designerAvailable" })
                    Require(report.GetProperty(key).ValueKind == JsonValueKind.Null, "Invented offline " + key);
                var list = await client.CallToolAsync("list_schematics", cancellationToken:ct);
                using var designs = JsonDocument.Parse(((TextContentBlock)list.Content.Single()).Text!);
                Require(designs.RootElement.GetArrayLength() == report.GetProperty("companionPresetCount").GetInt32(),
                    "Offline startup and listing disagree");
                var review = await client.CallToolAsync("review_ship",
                    new Dictionary<string,object?> { ["designId"]="sleek-cruiser" }, cancellationToken:ct);
                Require(review.StructuredContent!.Value.GetProperty("ok").GetBoolean(), "Offline cruiser review failed");
            }
            if (expected == "incompatible") Require(!report.GetProperty("matched").GetBoolean(), "False match");
            if (expected == "ready") Ready(report, tools.Count);
        }
    }

    internal static void PackedMod(Assembly mod)
    {
        var info = mod.GetType("FtdMcp.Core.BuildInfo", true)!;
        var identity = info.GetMethod("Read")!.Invoke(null, [mod]);
        var local = BuildInfo.Read(typeof(BuilderTools).Assembly);
        Require((string?)info.GetProperty("BuildRevision")!.GetValue(identity) == local.BuildRevision &&
            (string?)info.GetProperty("CatalogRevision")!.GetValue(identity) == local.CatalogRevision &&
            (int?)info.GetProperty("PresetCount")!.GetValue(identity) == local.PresetCount &&
            (string?)info.GetProperty("Fingerprint")!.GetValue(identity) == mod.ManifestModule.ModuleVersionId.ToString("N"),
            "Portable mod did not inherit this companion's build and catalog");
    }

    // Compile the embedded Core sources once and vary only the fleet resource.
    // Each load context gets its own real Catalog lazy initializer and MCP tools.
    internal static void CatalogVariants(IEnumerable<MetadataReference> references)
    {
        var host = typeof(BuilderTools).Assembly;
        string Source(string name)
        {
            using var reader = new StreamReader(host.GetManifestResourceStream(name)!);
            return reader.ReadToEnd();
        }
        var sources = host.GetManifestResourceNames().Where(n=>n.StartsWith("Plugin/") && n.EndsWith(".cs"))
            .Select(Source).Where(s=>s.Contains("namespace FtdMcp.Core;"))
            .Append($"[assembly: System.Reflection.AssemblyVersion(\"{typeof(Catalog).Assembly.GetName().Version}\")]")
            .Append("global using System; global using System.Collections.Generic; global using System.IO; " +
                    "global using System.Linq; global using System.Threading; global using System.Threading.Tasks;")
            .Select(s=>CSharpSyntaxTree.ParseText(s));
        var core = CSharpCompilation.Create("FtdMcp.Core", sources, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var fleet = JsonNode.Parse(Source("fleet.json"))!.AsArray();
        fleet.RemoveAt(fleet.Count-1);
        Verify(fleet.ToJsonString(), fleet.Count);
        Verify("{broken", null);
        // A valid hull with no propulsion mapping used to pass discovery but
        // throw when list_schematics tried to compute its propeller count.
        fleet[0]!["class"] = "unsupported";
        Verify(fleet.ToJsonString(), null);

        void Verify(string json, int? count)
        {
            var context = new AssemblyLoadContext("catalog", isCollectible:true);
            try
            {
                using var buffer = new MemoryStream();
                var resource = new ResourceDescription("fleet.json", () => new MemoryStream(Encoding.UTF8.GetBytes(json)), true);
                var emit = core.Emit(buffer, manifestResources:[resource]);
                Require(emit.Success, string.Join("\n",emit.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error)));
                buffer.Position = 0;
                context.LoadFromStream(buffer);
                var copy = context.LoadFromAssemblyPath(host.Location);
                var demo = copy.CreateInstance("FtdMcp.Host.DemoClient")!;
                var type = copy.GetType("FtdMcp.Host.BuilderTools", true)!;
                var tools = Activator.CreateInstance(type, demo)!;
                var result = (CallToolResult)type.GetMethod("CheckStartup")!.Invoke(tools,null)!;
                var report = result.StructuredContent!.Value;
                var tool = new Tool { Name="list_schematics", InputSchema=JsonSerializer.SerializeToElement(new { type="object" }) };
                var listed = (Tool)copy.GetType("FtdMcp.Host.ClientContract")!.GetMethod("Describe")!.Invoke(null,[tool])!;
                string list = (string)type.GetMethod("ListSchematics")!.Invoke(tools,null)!;
                if (count != null)
                {
                    using var data = JsonDocument.Parse(list);
                    Require(report.GetProperty("companionPresetCount").GetInt32() == count &&
                        report.GetProperty("companionBuild").GetString() == LiveOptions.BuildId &&
                        report.GetProperty("companionCatalogRevision").GetString() != BuildInfo.Read(host).CatalogRevision &&
                        data.RootElement.GetArrayLength() == count && listed.Description!.StartsWith($"List {count} "),
                        $"Expected {count} presets, got {listed.Description} and {report}");
                    return;
                }
                var review = (string)type.GetMethod("Review")!.Invoke(tools, ["sleek-cruiser",0,0,null])!;
                Require(report.GetProperty("status").GetString() == "catalog_error" &&
                    report.GetProperty("companionPresetCount").ValueKind == JsonValueKind.Null &&
                    listed.Description!.Contains("startup_check") && list.Contains("startup_check") && review.Contains("startup_check"),
                    "A broken catalog must leave discovery and recovery available");
            }
            finally { context.Unload(); }
        }
    }

    internal static async Task Bundle(string published)
    {
        var dir = Directory.CreateTempSubdirectory("ftdmcp-bundle-");
        string path = Path.Combine(dir.FullName,"ftdmcp.exe"), moved = path+".old";
        try
        {
            File.Copy(published, path);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            var transport = new StdioClientTransport(new() { Command=path, Arguments=["mcp","--demo"] });
            await using (var client = await McpClient.CreateAsync(transport, cancellationToken:ct))
            {
                var tools = await client.ListToolsAsync(cancellationToken:ct);
                try { File.Move(path,moved); }
                catch (IOException) { }
                Require(File.Exists(path), "Running bundle could be replaced after discovery");
                var check = await client.CallToolAsync("startup_check", cancellationToken:ct);
                Ready(check.StructuredContent!.Value,tools.Count);
            }
            File.Move(path,moved);
        }
        finally
        {
            File.Delete(path);
            File.Delete(moved);
            dir.Delete();
        }
    }
}
