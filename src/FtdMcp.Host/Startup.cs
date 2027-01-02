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
        Reply reply;
        try { reply = bridge.Send(new Request { Action = "startup", Protocol = LiveEdits.Protocol }); }
        catch (Exception ex) when (ex is IOException or TypeLoadException or TypeInitializationException or BadImageFormatException)
        {
            // A broken bridge dependency must not hide the local catalog diagnosis.
            reply = Reply.Fail("Bridge unavailable.");
        }
        var report = Startup.Describe(reply, probeRejected: !reply.Ok);
        report["mode"] = bridge is DemoClient ? "demo" : "game";
        if (bridge is DemoClient && report["status"]!.GetValue<string>() == "ready")
            report["nextAction"] = "The offline demo is ready. Start without --demo to check the game.";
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

    internal static JsonObject Describe(Reply reply, bool probeRejected = false)
    {
        var info = reply.ModInfo;
        string? version = Label(reply.ModVersion);
        string? build = reply.ModBuild == LiveOptions.BuildId ? LiveOptions.BuildId : Label(reply.ModBuild);
        int? protocol = reply.Protocol > 0 ? reply.Protocol : null;
        var fingerprint = Hex(info?.Fingerprint, 32);
        var revision = Hex(info?.BuildRevision, 64);
        var catalog = Hex(info?.CatalogRevision, 64);
        int? count = info?.PresetCount > 0 ? info.PresetCount : null;
        bool reached = reply.BridgeReachable ?? (reply.Ok || info != null || protocol != null || version != null || build != null);
        // Three-valued AND preserves unknowns unless a known difference rules out a match.
        static bool? Same(object? a, object? b) => a == null || b == null ? null : a.Equals(b);
        bool? matched = Same(version, LiveOptions.Version) & Same(build, LiveOptions.BuildId) &
            Same(protocol, LiveEdits.Protocol) & Same(revision, Local.BuildRevision) &
            Same(catalog, Local.CatalogRevision) & Same(count, Local.PresetCount);
        if (matched == true && fingerprint == null) matched = null;

        var (status, action) = Diagnose(reached, matched, reply.DesignerAvailable, probeRejected);
        return new JsonObject {
            ["status"] = status, ["nextAction"] = action, ["advertisedTools"] = ClientContract.ToolCount,
            ["companionFeatures"] = new JsonArray("linkedPlans", "recoveryReports", "regionPaging",
                "groupedUndo", "adaptivePlan", "bulkRemoval", "bulkReplacement", "reusableSelections", "resultDetail", "regionMaps", "wholeObjects", "savedPlans"),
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

    private static (string Status, string Action) Diagnose(bool reached, bool? matched, bool? designer, bool probeRejected)
    {
        if (Local.PresetCount == null) return ("catalog_error", CatalogRecovery);
        if (!reached)
            return ("bridge_unreachable", "Start the game with the mod enabled and retry startup_check. Local preset listing and review remain available.");
        if (matched == false)
            return ("incompatible", "Close the game and reinstall the matching mod with Install.ps1 -Tag <version-tag> or Install-Mod.cmd from the matching ZIP. Restart both processes and reconnect MCP.");
        if (matched == null || designer == null)
            return ("unverified", "Install a matching companion and mod with startup diagnostics, restart both and reconnect MCP.");
        if (!designer.Value)
            return ("designer_unavailable", "Open Neter Designer, join a team and retry startup_check.");
        if (probeRejected)
            return ("unverified", "The mod rejected the startup check. Retry startup_check after the game has finished loading.");
        return ("ready", "Use list_schematics or review_ship. Run inspect_construct before a live preview.");
    }
}
