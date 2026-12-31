# Contributing to FtD MCP

Use `dev` as the base for feature branches and pull requests. Keep `main` for reviewed changes that pass the **Offline checks** workflow job. Keep changes to the companion and game mod together when their wire contract changes.

## Where to work

| Directory | Contents |
| --- | --- |
| `src/FtdMcp.Core` | Plans, approvals, receipts, preset generation and shared contracts |
| `src/FtdMcp.Host` | MCP tools, terminal, voice, installer and portable mod compiler |
| `src/FtdMcp.Mod` | Game integration, native commands, permissions and readback |
| `tests/FtdMcp.Tests` | Executable checks, isolated game API fixture and demo client |
| `fleet` | Reference designs, gallery and generator |
| `.agents/skills/ftd-builder` | Shared player guidance for the companion and local agents |

## Update the builder skill

Edit [SKILL.md](.agents/skills/ftd-builder/SKILL.md) once. Keep the name and description in the YAML header and make the body usable without a checkout. The host serves the embedded guide on demand through the `builder_guide` tool and at `ftdmcp://guides/ftd-builder`. Keep discovery and tool execution independent of it. [AGENTS.md](AGENTS.md) and the [Claude Code entry](.claude/skills/ftd-builder/SKILL.md) point local agents to the same source. Keep that entry's YAML header identical. The offline suite checks this and that every tool named in the guide exists. Keep client setup in the README.

Check recommendations against tool schemas, native block settings and the fleet catalog. Try “what tools are available?”, “build me a sub”, “is the armour weak?” during an edit and “summarize this partial edit”. Check that a question gets a short direct answer without a pitch for more work. Check that exploration stays open, the assistant respects approval boundaries and session notes distinguish submitted work from verified results. The offline suite exercises tools before reading the guide on both transports. The release rehearsal also checks the packaged guide and published host.

## Before submitting

Run the [offline checks](README.md#development) with the .NET 10 SDK. The tests are a console program, so run them with `dotnet run`. The HTTP test needs loopback port 26865. The demo uses isolated ships. The test fixture cannot establish real game physics, native command timing or multiplayer synchronization.

The [CI workflow](https://github.com/seanmmitchell/ftdmcp/actions/workflows/ci.yml) runs on pushes and pull requests to `main` and `dev`. The protected **Offline checks** job requires success from both Linux and Windows. The Linux job runs the portable suite. The Windows job builds the ZIP, extracts it and exercises the published companion over stdio and HTTP. Both run the two-ship demo.

Use PowerShell 7.3+ and the .NET 10 SDK. Run the corresponding checks from the root of a source checkout.

```powershell
./Test.ps1
./Release.ps1 -OutputDirectory artifacts/verify
```

On Windows, the tests emulate commands when an English speech recognizer is installed. Use `-Speech` to make it mandatory. Use `-GamePath` to require compilation against your local FtD assemblies as well. For a full local release rehearsal, use a new output directory on each run.

```powershell
./Release.ps1 -Tag v0.8.0-rc1 -OutputDirectory artifacts/rehearsal -Speech -GamePath 'D:\SteamLibrary\steamapps\common\From The Depths'
```

Use [the Designer checklist](PLAN.md) for live testing. Keep live flags such as `--designer-proof` out of CI. That scenario spawns and edits ships. If changing the preset generator, regenerate the local gallery with `dotnet run --file fleet/UpdateGallery.cs` and review the diff.

Include a regression test for behavior changes. Describe the before and after behavior, the checks you ran, and any outstanding in-game checks. For issues, include the build IDs, protocol, and the smallest reproduction you can share. Remove personal paths, player identities and session data. Keep game assemblies, saves, blueprints, credentials and local build products out of commits.

## Releases

1. Keep the base version in `Directory.Build.props`, `src/FtdMcp.Mod/plugin.json` and `LiveOptions.Version` consistent. Set `LiveOptions.BuildId` to that version or add a candidate suffix such as `-rc4`. Update the corresponding `RELEASE-X.Y.Z.md`, guides and default build paths.
2. Merge the tested changes to `main`. Run **Release** manually in [Actions](https://github.com/seanmmitchell/ftdmcp/actions/workflows/release.yml) for a dry run. It retains the tested ZIP and SHA-256 file as the `ftdmcp-win-x64` artifact for seven days. A manual run never publishes.
3. When ready to publish, push a tag matching `v` plus the exact build ID on a commit in `main`. The tag workflow repeats the tests, verifies the tag still points to the tested commit, checks main history, and verifies the checksum before creating a GitHub Release. Candidate tags such as `v0.8.0-rc1` produce prereleases. A stable tag such as `v0.8.0` requires a matching stable build.

Local rehearsal files are in the chosen output directory under `dist`. The portable ZIP contains the companion, compiler, MIT license, guides and launcher scripts. It excludes game assemblies, compiled fixture output and player data.
