using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FtdMcp.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed partial class BuilderTools
{
    [McpServerTool(Name = "startup_check", ReadOnly = true),
     Description("Check this companion's loaded presets, mod build, bridge and Designer readiness. Works without the game. Run after starting or reconnecting.")]
    public CallToolResult CheckStartup()
    {
        var reply = bridge.Send(new Request { Action = "startup", Protocol = LiveEdits.Protocol });
        var report = Startup.Describe(reply);
        report["mode"] = bridge is DemoClient ? "demo" : "game";
        var data = JsonSerializer.SerializeToElement(report);
        return new CallToolResult {
            Content = [new TextContentBlock { Text = data.GetRawText() }], StructuredContent = data
        };
    }
}

internal static class Startup
{
    internal const string CatalogRecovery = "Restart the companion process from a fresh package directory and reconnect MCP. If startup_check still fails, reinstall the package.";
    internal static readonly BuildInfo Local = BuildInfo.Read(typeof(BuilderTools).Assembly);

    // Allow only version labels and fixed-size identifiers from the peer. In
    // particular, never forward the bridge message, settings, target or receipt.
    private static string? Label(string? value) => value is { Length: <= 48 } &&
        Regex.IsMatch(value, @"\A[0-9]+\.[0-9]+\.[0-9]+(-rc[0-9]+)?\z") ? value : null;
    private static string? Hex(string? value, int size) =>
        value?.Length == size && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : null;

    internal static JsonObject Describe(Reply reply)
    {
        var info = reply.ModInfo;
        string? version = Label(reply.ModVersion), build = Label(reply.ModBuild);
        int? protocol = reply.Protocol > 0 ? reply.Protocol : null;
        var fingerprint = Hex(info?.Fingerprint, 32);
        var revision = Hex(info?.BuildRevision, 64);
        var catalog = Hex(info?.CatalogRevision, 64);
        int? count = info?.PresetCount > 0 ? info.PresetCount : null;
        bool reached = info != null || protocol != null || version != null || build != null;
        bool mismatch = version != null && version != LiveOptions.Version ||
            build != null && build != LiveOptions.BuildId || protocol != null && protocol != LiveEdits.Protocol ||
            revision != null && Local.BuildRevision != null && revision != Local.BuildRevision ||
            catalog != null && Local.CatalogRevision != null && catalog != Local.CatalogRevision ||
            count != null && Local.PresetCount != null && count != Local.PresetCount;
        bool? matched = mismatch ? false :
            version != null && build != null && protocol != null && fingerprint != null &&
            revision != null && Local.BuildRevision != null && catalog != null && count != null &&
            Local.PresetCount != null ? true : null;
        var (status, action) = Local.PresetCount == null ? ("catalog_error", CatalogRecovery) :
            !reached ? ("bridge_unreachable", "Start the game with the mod enabled and retry startup_check. Local preset listing and review remain available.") :
            mismatch ? ("incompatible", "Close the game, install the mod from this companion's package, restart both processes and reconnect MCP.") :
            matched == null || reply.DesignerAvailable == null ?
                ("unverified", "Install a matching companion and mod with startup diagnostics, restart both and reconnect MCP.") :
            !reply.DesignerAvailable.Value ? ("designer_unavailable", "Open Neter Designer, join a team and retry startup_check.") :
            ("ready", "Use list_schematics or review_ship. Run inspect_construct before a live preview.");
        return new JsonObject {
            ["status"] = status, ["nextAction"] = action, ["advertisedTools"] = ClientContract.ToolCount,
            ["companionVersion"] = LiveOptions.Version, ["companionBuild"] = LiveOptions.BuildId,
            ["expectedProtocol"] = LiveEdits.Protocol, ["companionFingerprint"] = Local.Fingerprint,
            ["companionBuildRevision"] = Local.BuildRevision, ["companionCatalogRevision"] = Local.CatalogRevision,
            ["companionPresetCount"] = Local.PresetCount, ["bridgeReachable"] = reached,
            ["modVersion"] = version, ["modBuild"] = build, ["modProtocol"] = protocol,
            ["modFingerprint"] = fingerprint, ["modBuildRevision"] = revision,
            ["modCatalogRevision"] = catalog, ["modPresetCount"] = count,
            ["matched"] = matched, ["designerAvailable"] = reply.DesignerAvailable
        };
    }
}
