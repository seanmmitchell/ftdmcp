# FtD MCP

[![Windows CI](https://github.com/seanmmitchell/ftdmcp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/seanmmitchell/ftdmcp/actions/workflows/ci.yml)

Build and edit ships in **From the Depths** Designer with a local MCP client, the command line, or F8 voice commands. A C# mod runs inside the game. A Windows companion exposes 47 [Model Context Protocol](https://modelcontextprotocol.io/) tools to clients such as Codex and Claude Desktop.

> Preview two sleek frigates. Keep the first as a reference. On the second, show me how the outer propellers could help it turn while preserving a 20% power reserve. Wait for approval before making changes.

Start from [15 starter ships](fleet/DESIGNS.md), a saved blueprint, or a live copy. Each ship has its own ID, even when two copies have the same name. Changes to a copy leave the presets intact.

![Mistral cruiser deck plan and side profile](fleet/Mistral.png)

**0.7.0 RC4** targets Windows x64, FtD 4.4.5 and bridge protocol 7. This is an unofficial release candidate. Use disposable copies for live trials. In-game performance, adaptive steering under load and two-player behavior still need [live validation](PLAN.md).

## Try it without the game

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), open PowerShell in the repository root and run

```powershell
dotnet run --project src/FtdMcp.Host -- --demo
```

Type `build a new sleek cruiser`, `make it wider`, `inspect`, then `build it`. Type `quit` to exit. The demo uses an in-memory board. Native systems and physics require the game.

## Build and install on Windows

1. Install From the Depths through Steam and launch it once to create your player folder. Close the game and any running voice companion.
2. From a source checkout, run the following in PowerShell. The build script looks for the game in your Steam libraries. It compiles against your local game files and leaves your installation untouched.

   ```powershell
   .\Build.ps1
   ```

   For a custom library, use `./Build.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\From The Depths'` instead. To keep an earlier build, choose a fresh folder with `-OutputDirectory`.
3. Open `artifacts\0.7.0-rc4` or your chosen output folder. If you already have a built package, start here. Run **Install-Mod.cmd** from that folder. The installer backs up the previous mod under `FtdMcpBackups` in the player folder. For a custom player folder, copy only the built `FtdMcp` directory under its `Mods` folder.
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
      "command": "C:\\Games\\ftdmcp\\artifacts\\0.7.0-rc4\\ftdmcp.exe",
      "args": ["mcp"]
    }
  }
}
```

Check `edit_status` for the loaded versions. Use `inspect_construct` and `list_ships` before editing. Preview with `preview_edit`, submit the approved plan once with `apply_edit`, and track its operation ID with `verify_edit`. A timed-out or partial result can include successful edits. Check the original operation before trying again.

For a local HTTP client, run `.\ftdmcp.exe mcp --http` and connect to `http://127.0.0.1:26865/mcp`. Keep the listener private. It has no built-in account authentication. The local game bridge creates a per-run session file under `%LOCALAPPDATA%\FtdMcp`. Keep that file out of logs and bug reports.

### Use F8

Run **Start-Voice.cmd** in the build folder. With an English Windows speech recognizer and a microphone, hold F8, say **“Build two sleek frigates”**, then release. Review the preview before saying **“Build it”** or **“Cancel”**. Voice uses a fixed [command vocabulary](USAGE.md). For free-form design requests, use an MCP client.

## Guides

| Goal | Guide |
| --- | --- |
| Spawn and resize a ship, compare copies or use voice | [Designer and voice](USAGE.md) · [Fleet](fleet/DESIGNS.md) |
| Inspect systems, plan propulsion or commission a ship | [Engineering](ENGINEERING.md) · [Vehicle tuning](VEHICLES.md) |
| Inspect hull shape, move or reuse components | [Geometry](GEOMETRY.md) · [Assemblies](ASSEMBLIES.md) |
| Apply edits, undo work, save blueprints or recover a batch | [Live editing](LIVE-EDITING.md) · [Client behavior](CLIENT-RELIABILITY.md) |
| Test the candidate and configure limits | [RC4 guide](RELEASE-0.7.0.md) · [Example settings](ftdmcp.example.json) |

## Development

The solution contains the shared planning library, MCP host, game adapter and an executable test suite. Run the offline checks without a game installation or microphone.

```powershell
dotnet build FtdMcp.slnx -c Release
dotnet run --project tests/FtdMcp.Tests -c Release --no-build -- --http
dotnet run --project tests/FtdMcp.Tests -c Release --no-build -- --demo-proof
```

See [Contributing](CONTRIBUTING.md) for the branch workflow, game-linked checks and test boundaries.

## License

FtD MCP is available under the [MIT License](LICENSE). From the Depths and its game assemblies are separate products. The mod compiler uses the files from your own installation.

## Acknowledgments

The native prefab integration draws on [APS Generator](https://github.com/trk20/APS_Generator/tree/main/src/ApsGenerator.Mod). Item IDs and sizes were checked against installed game definitions with help from the community [block list](https://github.com/dedlike/FTD-HullCreator/blob/main/guidmap.json) and [size table](https://github.com/FRUCHTBA3R/FtD-Blueprint-Bot/blob/main/size_id_dictionary.json). Hosting uses the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk).
