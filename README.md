# FtD MCP

[![CI](https://github.com/seanmmitchell/ftdmcp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/seanmmitchell/ftdmcp/actions/workflows/ci.yml) · [Releases](https://github.com/seanmmitchell/ftdmcp/releases) · [MIT](LICENSE)

Build and edit ships in **From the Depths** Designer with a local MCP client, the command line, or F8 voice commands. A C# mod runs inside the game. A Windows companion exposes 51 [Model Context Protocol](https://modelcontextprotocol.io/) tools to clients such as Codex and Claude Desktop.

> Preview two sleek frigates. Keep the first as a reference. On the second, show me how the outer propellers could help it turn while preserving a 20% power reserve. Wait for approval before making changes.

Choose from [18 starter ships](fleet/DESIGNS.md), including [three submarines](fleet/DESIGNS.md#try-a-submarine), or start from a saved blueprint or a live copy. Each ship has its own ID, even when two copies have the same name. Changes to a copy leave the presets intact.

![Mistral cruiser deck plan and side profile](fleet/Mistral.png)

**0.8.0 RC2** targets Windows x64, FtD 4.4.5 and bridge protocol 7. This is an unofficial release candidate. Use disposable copies for live trials. In-game performance, adaptive steering under load and two-player behavior still need [live validation](docs/PLAN.md).

## Try it without the game

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), open PowerShell in the repository root and run

```powershell
dotnet run --project src/FtdMcp.Host -- --demo
```

Type `build a new sleek cruiser`, `make it wider`, `inspect`, then `build it`. Type `quit` to exit. The demo uses an in-memory board. Native systems and physics require the game.

## Build and install on Windows

### Quick install from GitHub

Use 64-bit Windows, PowerShell 5.1 or newer and a current [GitHub CLI](https://cli.github.com/) with `gh release verify-asset`. Run `gh auth login` if needed. Launch From the Depths once, then close it. Choose an **Immutable** [release](https://github.com/seanmmitchell/ftdmcp/releases) that lists `Install.ps1` and `ftdmcp.exe`. Earlier ZIP-only builds cannot use this installer.

From a fresh folder, replace the example tag with your chosen release. Verify the script before running it.

```powershell
$repo = 'github.com/seanmmitchell/ftdmcp'
$tag = 'v0.8.0-rc2'
& {
    $ErrorActionPreference = 'Stop'
    gh release download $tag --repo $repo --pattern Install.ps1
    if ($LASTEXITCODE) { throw 'Installer download failed' }
    gh release verify-asset $tag .\Install.ps1 --repo $repo
    if ($LASTEXITCODE) { throw 'Installer verification failed' }
    .\Install.ps1 -Tag $tag
}
```

From a trusted checkout you can run `.\Install.ps1` directly for the latest stable release. Candidates require an explicit `-Tag`. Add `-CompanionOnly` to skip the game entirely or `-InstallRoot 'D:\Tools\FtD'` to choose a different parent folder.

The script downloads just the self-contained EXE, checks its SHA-256 and verifies GitHub's signed release attestation before execution. This verifies the GitHub release, without a Windows Authenticode certificate. It skips the SDK build and ZIP extraction. The ZIP is smaller to download. Repeat installs recheck the cached EXE and compile a fresh mod against your game files. The installer backs up the previous mod under `FtdMcpBackups`.

Use the printed path (by default `%LOCALAPPDATA%\Programs\FtdMcp\<tag>\ftdmcp.exe`) for your MCP client. Open that folder to run `.\ftdmcp.exe --demo` or `.\ftdmcp.exe --voice --speak`. Upgrading keeps older versions in separate folders. Update the client path, restart the game and reconnect the client. To roll back, rerun the installer with the older tag and switch the client back too.

### Portable ZIP or source build

Download the Windows ZIP and its `.sha256` file from [Releases](https://github.com/seanmmitchell/ftdmcp/releases). Compare the hash with `Get-FileHash .\FtdMcp-0.8.0-rc2-win-x64.zip` using the filename for your version. For immutable releases, also run `gh release verify-asset $tag .\FtdMcp-0.8.0-rc2-win-x64.zip --repo $repo` with the matching tag and file. Extract into a fresh writable folder. Follow steps 1, 3 and 4 below. The ZIP includes launchers and guides and needs no separate SDK.

1. Install From the Depths through Steam and launch it once to create your player folder. Close the game and any running voice companion.
2. From a source checkout, run the following in PowerShell. The build script looks for the game in your Steam libraries. It compiles against your local game files and leaves your installation untouched.

   ```powershell
   .\Build.ps1
   ```

   For a custom library, use `./Build.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\From The Depths'` instead. To keep an earlier build, choose a fresh folder with `-OutputDirectory`.
3. Open the extracted folder or your local build output (default `artifacts\0.8.0-rc2`). Run **Install-Mod.cmd**. The installer backs up the previous mod under `FtdMcpBackups` in the player folder. If automatic Steam detection fails, run `.\ftdmcp.exe pack 'D:\SteamLibrary\steamapps\common\From The Depths'` with the correct game path and retry. For a custom player folder, run `pack` first if necessary, then copy the built `FtdMcp` directory under that folder’s `Mods`.
4. Launch the game and open Neter Designer. Choose MCP, voice or both. Keep the companion and mod on the same build.

### Connect an MCP client

Use the full path to the built `ftdmcp.exe`. With Codex, run this from the build folder and start a fresh chat.

```powershell
codex mcp add ftdmcp -- (Resolve-Path .\ftdmcp.exe).Path mcp
```

For a JSON-based stdio client, merge this entry into its MCP configuration and replace the example path.

```json
{
  "mcpServers": {
    "ftdmcp": {
      "command": "C:\\Games\\ftdmcp\\artifacts\\0.8.0-rc2\\ftdmcp.exe",
      "args": ["mcp"]
    }
  }
}
```

Run [`startup_check`](docs/CLIENT-RELIABILITY.md#check-startup) after connecting. It checks the loaded builds, embedded presets and Designer availability. You can list and review presets with the game closed. When upgrading, use a fresh folder and restart the companion before refreshing discovery.

Large region and damage queries return a selection ID. Use `refine_selection` to exclude protected areas and pass the result directly to `preview_edit`. See the [selection examples and response modes](docs/CLIENT-RELIABILITY.md#reuse-a-selection).

Use `inspect_construct` and `list_ships` before editing. Preview with `preview_edit`, submit the approved plan once with `apply_edit`, and track its operation ID with `verify_edit`. A timed-out or partial result can include successful edits. Check the original operation before trying again.

For a local HTTP client, run `.\ftdmcp.exe mcp --http` and connect to `http://127.0.0.1:26865/mcp`. Keep the listener private. It has no built-in account authentication. The local game bridge creates a per-run session file under `%LOCALAPPDATA%\FtdMcp`. Keep that file out of logs and bug reports.

### Share one MCP host across chats

For one connection, plain `mcp` avoids the extra relay. The executable keeps its embedded assemblies uncompressed so Windows can share mapped pages across processes. The portable ZIP compresses them for download.

When several chats run the same companion, append `--shared` to the stdio arguments. For Codex, use this command from the new build folder and reconnect the client.

```powershell
codex mcp add ftdmcp -- (Resolve-Path .\ftdmcp.exe).Path mcp --shared
```

Use `"args": ["mcp", "--shared"]` in a JSON configuration. Each client still has a small stdio relay process. The first relay starts a worker automatically. Further relays connect through separate current-user pipes to the same worker. No HTTP port is opened. Use plain `mcp` for a dedicated process or if your client blocks child processes or local pipes.

The worker exits **60 seconds after the last relay disconnects**. An open chat can stay quiet indefinitely. Closing the game alone does not disconnect a chat. Set `FTDMCP_IDLE_SECONDS` in the client environment to change the grace period (1–86400 seconds). Clients must use the same build, installation folder, user profile, elevation, mode and timeout to share. Settings such as `ResponseKiB` reload only after every shared chat closes and the worker exits. `mcp --shared --demo` shares a separate offline board which resets on worker exit.

The first relay is the parent process of the worker. A client that force-closes its whole process tree also ends the worker and disconnects the other chats. Reconnecting starts a new one. Use plain `mcp` for such a client.

The worker does not replay interrupted requests. If the connection drops during an edit, reconnect and check the original operation with `verify_edit`. Live plans and approvals belong to the game. See [preview expiry](docs/LIVE-EDITING.md#apply-a-reviewed-change).

The companion checks its managed heap once tool calls and discovery have been quiet for 30 seconds and at least five minutes have passed since its last requested compaction. It requests compaction at 128 MiB, or at 64 MiB under high system memory pressure. The game keeps its own garbage collection policy.

### Optional building and session guidance

Try “Build me a sub for coastal patrol” or “Check this destroyer's steering and repairs, then put the main guns and missiles on separate inputs.” The [builder skill](.agents/skills/ftd-builder/SKILL.md) helps the assistant compare presets, explain tradeoffs and plan edits. It works through chat. F8 still uses [fixed phrases](docs/USAGE.md).

Explore the tools directly. The companion sends no guide at startup and all tools work independently of it. Any client can call `builder_guide` to read the guide, including in sessions outside this folder. Clients with MCP resource support can also discover the guide via `resources/list` and read `ftdmcp://guides/ftd-builder` via `resources/read` over stdio or HTTP. This resource is separate from the in-game `list_resources` tool.

- [Codex](https://learn.chatgpt.com/docs/build-skills) can discover `.agents/skills/ftd-builder` in this project.
- [Claude Code](https://code.claude.com/docs/en/skills) can discover it here through `.claude/skills/ftd-builder`, which points to the same guide. Use `/ftd-builder` to load it yourself. For another project, copy the `.agents` version into that project's `.claude/skills/` and refresh it when updating.
- Other clients can read [AGENTS.md](AGENTS.md) and follow its link to the same file.

For a handoff, try “Use the builder guide to summarize this session. What changed, what failed, and what is left to do?” The assistant can annotate a journal you specify or return the note in chat. It works from session evidence you make available. Reading the guide starts no recording and gives the assistant no access to previous conversations.

### Use F8

Run **Start-Voice.cmd** in the build folder. With an English Windows speech recognizer and a microphone, hold F8, say **“Build two sleek frigates”**, then release. Review the preview before saying **“Build it”** or **“Cancel”**. Voice uses a fixed [command vocabulary](docs/USAGE.md). For free-form design requests, use an MCP client.

## Guides

| Goal | Guide |
| --- | --- |
| Spawn and resize a ship, compare copies or use voice | [Designer and voice](docs/USAGE.md) · [Fleet](fleet/DESIGNS.md) |
| Inspect systems, plan propulsion or commission a ship | [Engineering](docs/ENGINEERING.md) · [Vehicle tuning](docs/VEHICLES.md) |
| Inspect hull shape, move or reuse components | [Geometry](docs/GEOMETRY.md) · [Assemblies](docs/ASSEMBLIES.md) |
| Apply edits, undo work, save blueprints or recover a batch | [Live editing](docs/LIVE-EDITING.md) · [Client behavior](docs/CLIENT-RELIABILITY.md) |
| Test the candidate and configure limits | [RC2 guide](docs/releases/0.8.0.md) · [Example settings](ftdmcp.example.json) |

Notes for earlier versions are in `docs/releases` in the repository. The ZIP has only its own version's notes.

## Development

The solution contains the shared planning library, MCP host, game adapter and an executable test suite. Run the offline checks with PowerShell 7.3 or newer and the .NET 10 SDK. No game installation or microphone is required.

```powershell
./Test.ps1
```

See [Contributing](CONTRIBUTING.md) for the branch workflow, game-linked checks and release process.

## License

FtD MCP is available under the [MIT License](LICENSE). From the Depths and its game assemblies are separate products. The mod compiler uses the files from your own installation.

## Acknowledgments

The native prefab integration draws on [APS Generator](https://github.com/trk20/APS_Generator/tree/main/src/ApsGenerator.Mod). Item IDs and sizes were checked against installed game definitions with help from the community [block list](https://github.com/dedlike/FTD-HullCreator/blob/main/guidmap.json) and [size table](https://github.com/FRUCHTBA3R/FtD-Blueprint-Bot/blob/main/size_id_dictionary.json). Hosting uses the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk).
