# Contributing to FtD MCP

This file covers how to make a change. [LLM.md](LLM.md) holds the rules that must not be broken and the check commands. Agents read it first.

Use `dev` as the base for feature branches and pull requests. Keep `main` for reviewed changes that pass the **Offline checks** workflow job. Keep changes to the companion and game mod together when their wire contract changes.

## Where to work

| Directory | Contents |
| --- | --- |
| `src/FtdMcp.Core` | Plans, approvals, receipts, preset generation and shared contracts |
| `src/FtdMcp.Host` | MCP tools, terminal, voice, installer and portable mod compiler |
| `src/FtdMcp.Mod` | Game integration, native commands, permissions and readback |
| `tests/FtdMcp.Tests` | Executable checks, isolated game API fixture and demo client |
| `fleet` | Reference designs, gallery and generator |
| `docs` | Player guides and the live-testing checklist. `docs/releases` has one file per version |
| `.agents/skills/ftd-builder` | Shared player guidance for the companion and local agents |
| `.agents/skills/review-loop` | The review that comes before every push |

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
./Release.ps1 -Tag v0.8.0-rc2 -OutputDirectory artifacts/rehearsal -Speech -GamePath 'D:\SteamLibrary\steamapps\common\From The Depths'
```

Use [the Designer checklist](docs/PLAN.md) for live testing. Keep live flags such as `--designer-proof` out of CI. That scenario spawns and edits ships. If changing the preset generator, regenerate the local gallery with `dotnet run --file fleet/UpdateGallery.cs` and review the diff.

Include a regression test for behavior changes. Describe the before and after behavior, the checks you ran, and any outstanding in-game checks. For issues, include the build IDs, protocol, and the smallest reproduction you can share. Remove personal paths, player identities and session data. Keep game assemblies, saves, blueprints, credentials and local build products out of commits.

## Review before you push

Every push follows a review round that comes back **CLEAN** from at least one independent reviewer: a person or agent that did not write the change.

- Agents run the review-loop skill in `.agents/skills/review-loop/SKILL.md`. It asks whether to use one reviewer, two split by scope, or something else. It runs the checks, gives the committed diff to reviewer agents in a separate review worktree, fixes what they demonstrate, and repeats until a round is CLEAN.
- People can run the same skill through their agent, or get an equivalent review from another person before pushing.
- One reviewer is the minimum. Two suit a substantial or risky change, such as the wire contract, approvals, undo or the installer.
- A finding is fixed only after it is reproduced, and not by the reviewer who raised it.
- CLEAN counts only with the reviewer's coverage, at least one cleared `file:line`, the commands run with skip counts, and mutation results where behavior changed.
- Record the result in the PR's **Review** section.

Nothing blocks a push mechanically: this rule holds because contributors keep it.

## Pull requests

- Open the PR into `dev` with the template filled in. One change per branch, named `<type>/<slug>`: `feat/`, `fix/`, `docs/`, `ci/` or `chore/`.
- **Offline checks**, **Agent docs**, **PR evidence** and **No DO NOT MERGE label** run on PRs and must pass before a merge. Review threads must be resolved.
- Commits written with an agent carry a `Co-Authored-By:` trailer for that agent.
- Nobody merges their own PR, or enables auto-merge, without the maintainer's explicit approval for that merge.

## Screenshots and recordings

A PR that changes what a player sees must show it: the fleet gallery, the deck preview or the banner in the game. Pictures and recordings are **attached to the PR for review and never committed**. The one exception is documentation: a picture that a guide needs is listed by path in `allowMedia` in `.github/pr-evidence.json`, added in the same PR and judged by the review.

- With gh 2.99 or later, `gh pr create`, `gh pr edit` and `gh pr comment` take `--attach './file.png#alt text'`.
- Attach 1 to 5 of the most critical previews to the PR description. More than 5 fails the **PR evidence** check, and so does an image or video file outside the allowlist.
- Redact player names, session details and local paths.
- Keep them outside the repository, or in the git-ignored `.evidence/` folder.

## Agent files

`AGENTS.md` and `CLAUDE.md` are identical and only route. Put rules for work on the software in [LLM.md](LLM.md), the way changes are made in this file, and guidance for players in the builder skill. The review workflow lives in `.agents/`, with thin adapters in `.claude/` and `.codex/`. Run `node .agents/scripts/check-agent-docs.mjs` after changing any of them.

`AGENTS.md`, `LLM.md` and this file also ship in the portable ZIP, which leaves out the review files. Refer to those by path, not with a link.

## Releases

1. Keep the base version in `Directory.Build.props`, `src/FtdMcp.Mod/plugin.json` and `LiveOptions.Version` consistent. Set `LiveOptions.BuildId` to that version or add a candidate suffix such as `-rc4`. Update the corresponding `docs/releases/X.Y.Z.md` and its row in `docs/README.md`, the guides and default build paths.
2. Before the first tag, enable **Settings → General → Releases → Enable release immutability** for this repository. Check `gh api repos/seanmmitchell/ftdmcp/immutable-releases --jq .enabled` returns `true`. The [settings endpoint](https://docs.github.com/en/rest/repos/repos#check-if-immutable-releases-are-enabled-for-a-repository) requires administration read access. Store a fine-grained token restricted to this repository with **Administration: Read-only** as the Actions secret `RELEASE_POLICY_READ_TOKEN`. Renew it before expiry. Only the policy check uses it. The workflow's built-in token publishes. A missing token, unreadable setting or disabled policy stops publication.
3. Merge tested changes to `main`. Run **Release** manually in [Actions](https://github.com/seanmmitchell/ftdmcp/actions/workflows/release.yml) for a dry run. It retains the portable ZIP, the same tested `ftdmcp.exe`, `Install.ps1`, `LICENSE` and individual SHA-256 files as the `ftdmcp-win-x64` artifact for seven days. A manual run skips the privileged job. CI exercises the installer and publication with a simulated GitHub CLI.
4. When ready to publish, push a tag matching `v` plus the exact build ID on a commit in `main`. Candidate tags such as `v0.8.0-rc2` produce prereleases. A stable tag such as `v0.8.0` requires a matching stable build. The workflow repeats the tests, checks main history, checksums, immutability policy and tag, then uses `gh release create` to upload all files to a draft before publication.
5. GitHub locks the tag and assets on publication and signs the [release attestation](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases). The workflow checks the published immutable flag and verifies the release and payloads. If verification fails after publication, inspect the release and retry verification with `gh release verify <tag>` and `gh release verify-asset <tag> <file>` from the repository. A failed check cannot undo publication. Correct a bad release with a new build ID and tag.

Local rehearsal files are in the chosen output directory under `dist`. The portable ZIP contains the companion, compiler, MIT license, guides and launcher scripts. It excludes game assemblies, compiled fixture output and player data.
