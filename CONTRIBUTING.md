# Contributing to FtD MCP

Use `dev` as the base for feature branches and pull requests. Keep `main` for reviewed changes that pass the **Offline checks** workflow job. Keep changes to the companion and game mod together when their wire contract changes.

## Where to work

| Directory | Contents |
| --- | --- |
| `src/FtdMcp.Core` | Plans, approvals, receipts, preset generation and shared contracts |
| `src/FtdMcp.Host` | MCP tools, terminal, voice, installer and portable mod compiler |
| `src/FtdMcp.Mod` | Game integration, native commands, permissions and readback |
| `tests/FtdMcp.Tests` | Executable checks, isolated game API fixture and demo client |
| `fleet` | The 15 reference designs, gallery and generator |

## Before submitting

Run the [offline checks](README.md#development) with the .NET 10 SDK. The tests are a console program, so run them with `dotnet run`. The HTTP test needs loopback port 26865. The demo uses isolated ships. The test fixture cannot establish real game physics, native command timing or multiplayer synchronization.

To test the same published Windows executable as CI, run these commands in a fresh checkout.

```powershell
.\Build.ps1 -CompanionOnly -OutputDirectory artifacts/ci
$env:FTDMCP_TEST_EXE = (Resolve-Path .\artifacts\ci\ftdmcp.exe).Path
dotnet run --project tests/FtdMcp.Tests -c Release -- --http
dotnet run --project tests/FtdMcp.Tests -c Release -- --demo-proof
```

For optional Windows speech emulation, add `--speech` after the argument separator. This requires an English speech recognizer. To compile the adapter against an installed game, point `FTD_MANAGED` to its managed libraries.

```powershell
$env:FTD_MANAGED = 'D:\SteamLibrary\steamapps\common\From The Depths\From_The_Depths_Data\Managed'
dotnet build FtdMcp.slnx -p:RequireGame=true
```

Use [the Designer checklist](PLAN.md) for live testing. Keep live flags such as `--designer-proof` out of CI. That scenario spawns and edits ships. If changing the preset generator, regenerate the local gallery with `dotnet run --file fleet/UpdateGallery.cs` and review the diff.

Include a regression test for behavior changes. Describe the before and after behavior, the checks you ran, and any outstanding in-game checks. For issues, include the build IDs, protocol, and the smallest reproduction you can share. Remove personal paths, player identities and session data. Keep game assemblies, saves, blueprints, credentials and local build products out of commits.
