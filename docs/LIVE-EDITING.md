# FtD MCP 0.8.0 · Combat systems

Use the matching 0.8.0 mod and companion. Version 0.8 uses live protocol 7. The combat and [engineering tools](ENGINEERING.md) require Designer. The offline demo can test discovery, approvals and basic placement. It cannot supply combat readings or write player files.

## Start with a copy

1. Use `list_blueprints` to find the personal design. Use its `FileId` with `preview_fleet` and confirm the spawn with `apply_build`. Keep the original file intact.
2. Use `list_ships` to find the new `ShipId`. Recheck after a reload. Use `inspect_systems` for child grids and their parent cells. Each grid has its own local coordinates.
3. Call `list_resources` for materials, access, energy and supply. Run `check_weapons` twice, at least half a game second apart, before deciding a network is disconnected.
4. Use `inspect_aps`, `inspect_missiles` or `inspect_ai` to read a system. Add the proposed settings to obtain `Suggested` operations. These tools do not apply the proposal.

## Apply a reviewed change

Pass `Suggested` as `operations` to `preview_edit` on the same ship. Keep the returned `PreviewId` and `Receipt.OperationId`. When the receipt says `preparing`, use `verify_edit` with the same operation ID. For example, `{"operationId":"fit-1","waitMs":5000,"summary":true}` waits for review, completion, a blocker or uncertainty. Omit `waitMs` or pass zero to read immediately. The maximum is 30000 ms. The companion checks at intervals of 100 to 500 ms. A timeout returns the last observed page with `WaitExpired: true` (`waitExpired` in structured output). If no read finished, it reports the attempted ID without inventing counts. Continue checking that ID. Timing out or disconnecting only ends the wait. Never replay the edit. Inspect each step, its status, affected grid and cell, material cost and reversibility. Valid independent steps can proceed when others fail. Use `dependsOn` for true prerequisites.

A local live edit preview expires after 30 minutes without review. The timer starts when preparation finishes. Reading the preview with `verify_edit`, repeating its matching preview request or an apply refused for missing approval renews it. Once expired, inspect the ship again and review a fresh preview before applying. Expiry leaves submitted edits, receipts, undo history and session approval intact. Guest proposals and incomplete uploads keep their own time limits.

Set `PreviewIdleMinutes` in `%LOCALAPPDATA%\FtdMcp\ftdmcp.json` to 1–1440 minutes or 0 to disable expiry. Restart the game to reload the setting. Check `edit_status` for the effective value.

After the player grants session approval in chat, use `apply_edit` with the same IDs. The example assumes the player approved modifying existing work.

```json
{
  "shipId": "<ship>",
  "operationId": "<operation>",
  "previewId": "<preview>",
  "confirmSession": true,
  "editApproved": true
}
```

With one offer pending, F8 “approve this ship” can confirm and apply it. “Cancel live edit” dismisses the offer. “Revoke editing” ends the selected session grant. The detailed configuration commands use MCP. F8 uses the existing English confirmation grammar.

Use `verify_edit` after a timeout. Never reissue a pending operation with a new ID. Reinspect effective settings after the network settles. To undo, call `undo_edit` with `originalId`, a fresh `operationId`, `shipId` and `editApproved` for changes to player work. Undo skips changed blocks and supports. It restores eligible configuration values. It cannot restore spent ammunition, combat damage or unloaded rounds.

In multiplayer the host executes native edits. Guests can propose up to 16 steps per review with `requestHost` on `preview_edit`. Each guest proposal needs the host’s explicit confirmation. Local plans can span multiple 256-step parts under one approval. Check current capacity with `edit_status`. Creation of an AI routine or ship shell needs a reviewed preview and has no automatic removal.

## Replace or remove a group of blocks

For a material change, prefer one `preview_edit` with a `replace` selector. This example assumes the chosen cells are clear of other systems. Substitute installed item names or GUIDs for the exact source and destination shapes.

```json
{"shipId":"<ship>","operationId":"refit-trial-01","replace":{"min":[-2,0,-6],"max":[2,0,-2],"block":"<source GUID>","withBlock":"<replacement GUID>"}}
```

Check the selected roots with `verify_edit`. Replacement preserves rotation and colour and requires an identical footprint. The native refit and erase shortcuts require an exact match to approved targets. Other selections use bounded dispatches with shared connectivity checks when safe. See the [test guide](releases/0.8.0.md) for cancellation and undo.

Use one `preview_edit` and one `apply_edit` for the whole group. All 0.8.0 builds accept an `operations` array with one `{"action":"remove","cell":[x,y,z]}` per block root. Use that form for mixed edits and guest proposals.

A local player or host can pass `remove` instead of `operations`. Inspect the region first. The examples use illustrative ship-local cells.

```json
{"shipId":"<ship>","remove":{"grid":"main","cells":[[-2,-4,-36],[2,-4,-36]]}}
```

Any occupied cell identifies the entire block. Multiple hits on the same beam count once. For a larger group, use an inclusive box and an exact installed name or GUID from `search_blocks`.

```json
{"shipId":"<ship>","remove":{"min":[-4,-6,-38],"max":[4,-4,-36],"block":"<exact item GUID>"}}
```

Use `allBlocks:true` in place of `block` only when the entire box should be cleared. Select up to 8,192 cells or scan an inclusive box of up to 8,192 cells on one grid. The resource check applies to the expanded plan. A box that clips a matching beam is rejected. Exclude child roots, decorations and destroyed blocks. Leave a supporting structure outside the selection.

Review the selected blocks and reversibility before applying. If the preview is still `preparing`, call `verify_edit` with its operation ID until it says `preview`. Apply once with the IDs and approval described above. The queue works from the outside inward and checks each target and its supports again. The batch can succeed partially. A changed or unsafe target is skipped and independent steps continue.

For `pending` work, use `verify_edit` with `{"operationId":"<operation>","summary":true}` to see counts and exceptions. Use `detail="full"` for full results and live readback. Large responses default to compact views. See [selection and paging examples](CLIENT-RELIABILITY.md#reuse-a-selection). Keep the same operation ID through timeouts.

## Missile banks

Use `inspect_missiles` on a controller cell or individual connected pad. This example targets the forward controller on the original Basalt layout. Confirm the cell before use.

```json
{"shipId":"<ship>","grid":"main","cell":[0,-8,39],"slots":14,"size":"medium"}
```

Check controller identity, connected and matching pad counts, loaded tubes, gantries, component order and warnings. A loaded launcher can contain a body-only missile. Set `catalog` to true for installed IDs and parameter ranges. Use `NextOffset` for further pages. Supply a pad cell to get defaults for its size.

Copy a returned `Recipe` into the `recipe` input. Components run from tail to nose. Use comma-separated IDs or exact game names. Parameters are positional in parentheses, separated by a vertical bar. Omitted parameters take the component defaults. Copy the full encoded recipe to preserve tuning. The mod checks slot count, size selection, locks, parameter ranges, native placement rules and body-only designs on a detached copy. Review guidance, propulsion and fuel warnings before use.

Only matching connected pads on the current page receive suggestions. Collect all pages before previewing. Check the returned `ownerCell` values. The mod rechecks the owning controller on dispatch. Read both banks again after applying.

## APS firing pieces

Use `inspect_aps` without a cell for a summary. Supply the current child grid and firing piece cell for detailed racks, clip counts, feeder assignments, connected hardware and settings. Follow `NextOffset` until the pages are exhausted.

```json
{
  "shipId":"<ship>",
  "grid":"<child grid>",
  "cell":[0,10,1],
  "settings":{
    "desiredGauge":"0.03",
    "forceDesiredGauge":"true",
    "barrelCount":"6",
    "barrelSpacing":"0.09",
    "allowBarrelSpin":"true",
    "maxFireRatePerMinute":"2400"
  }
}
```

Settings use strings. Gauge and spacing use metres. Valid gauge is 0.018–0.5 m, spacing 0–0.5 m, barrel count 1–6 and rate 1–2,400 RPM. Check `EffectiveGaugeMm` and `HasEnoughGaugeIncreases` after applying. Physical barrel block count differs from rotating barrel count. Other keys include `invertSpinDirection`, `disableBarrelReciprocation`, `allowRailgunSpin`, `idleAzimuth`, `idleElevation`, `aimingArc`, `energyToUse`, `fractionForAccuracy`, `dontFireBelow`, `untouchableReserve` and `allowSemiChargedRailFiring`.

**Ammunition.** Find the desired round in `Shells`. Pass its actual `Index` as `settings.shellIndex` to generate feeder assignments on this gun. Use the string `none` to disconnect. Existing rounds stay intact. To create a new ship round, send only `newShellName` and `shellModules` in `settings`. Enter 1–20 names from `AvailableModules` in nose-to-base order. FtD validates the layout with native module defaults. After applying, re-read the new index and assign it in a separate preview. Individual module parameter tuning and editing existing shared rounds are outside this tool.

**Barrels and cooling.** Use `search_blocks` and ordinary place or replace operations for barrel segments, bore evacuators, mantlets, gauge increasers and coolers. To size extra cooling, use the same firing piece coordinates and a top-level `targetCoolingRpm` such as 2400, omitting `settings`. The planner uses the current barrel and slowest assigned shell. It proposes up to 24 straight coolers at free adjacent faces on linked hardware. Review `CoolingPlan.Remaining`, attachments and clearance. Reinspect after each pass. Automatic planning depends on an installed straight cooler definition.

Compare estimated cooling, loader, fed-loader, intake and recoil recovery limits with the configured ceiling. The estimates describe the current hardware and shell assumptions. Use telemetry to measure sustained performance through a belt reload.

## AI behaviour and navigation

Call `inspect_ai` with a mainframe cell. Multiple mainframes retain independent routine lists. Select installed routines by numeric ID. The aliases `ship` and `circle` select matching routines or propose adding them when absent.

```json
{
  "shipId":"<ship>",
  "cell":[0,-8,-7],
  "settings":{
    "movement":"Automatic",
    "manoeuvre":"ship",
    "behaviour":"circle",
    "circleDistance":"1000",
    "preferredSide":"Both",
    "altReferenceType":"OnWater",
    "waterDepthRequired":"30",
    "turningCircle":"300"
  }
}
```

Use `Left`, `Right` or `Both` for side selection. Additional keys cover firing, reverse, approach and retreat angles, altitude bounds, terrain prediction, collision avoidance, stopping distance, slowdown, restart, ideal pitch and hover. Check active routine names, measured turn, available processing, sensors and controller links. A new manoeuvre needs time under way before its turn reading is useful.

## Clearance and combat trials

`check_weapons` checks a full yaw sweep of occupied turret cells against parent-grid cells. It also checks APS networks, feed and cooling links, missile exit paths for 12 m and weapon controllers. Supply `operations` for a proposed layout on existing grids. Placement previews request the same advisory check automatically. A full-turn sweep can flag areas outside the configured firing arc or near slopes. It omits moving sibling collisions and detailed mesh geometry. Only a live traverse establishes actual motion.

Preview scans cover up to 16,000 blocks. Explicit scans cover up to 200,000 with additional cell and sweep work bounds. An incomplete scan reports a limit. Predicted overlays use geometry. Recheck native connections after placement and allow at least half a game second between samples.

Call `combat_telemetry` on a disposable copy with a stationary target. The tool observes the trial. It never fires a weapon.

```json
{"shipId":"<ship>","mode":"start","durationSeconds":60}
```

Use `read` during the trial and `stop` to finish early. Use `reset` to clear it. One trial per ship can track up to 64 APS firing pieces and missile pads for 1–300 game seconds. Use grid and cell at start to isolate one gun or bank. Up to four ship trials can coexist. Samples arrive roughly every quarter game second and expire ten game minutes after the scheduled end or on session reset.

Shots and hits are deltas of game counters. The APS counter uses FtD’s internal tooltip property. Missing counters produce nulls. A hit may belong to a projectile fired before the window. Reload observations count increases in ready rounds between samples. Record a baseline, repeat from each broadside, and compare the first ten seconds with the whole trial.

## Save the current design

After pending jobs finish and the player asks to save, use `save_blueprint` on a locally authored vehicle in solo or host Designer. Leave out `name` to save over the ship's current design.

```json
{"shipId":"<ship>","confirmSave":true}
```

The mod finds the saved design with the ship's name, including in subfolders, and saves over it with the game's own save. FtD raises the design's version if the ship changed and keeps the file it replaced beside it as `.blueprint_backup`. Each save replaces that backup, so it is one step back. The game's autosaves are separate. A ship with no saved design gets its first file.

The save is refused, with nothing written, when:

- The ship is new from a preset or a live copy, and its name already belongs to a saved design.
- The saved design has a higher version than this ship.
- Several saved designs share the name.
- The ship has 30 blocks or fewer and the saved design has more. FtD's save screen has the same minimum.

## Save a separate copy

Pass a fresh `name` to create a new file. This never overwrites. The live ship keeps its own name, except that the first save of a new ship also names it.

```json
{"shipId":"<ship>","name":"Nightjar","confirmSave":true}
```

Use 1–60 characters starting with a letter or digit. Spaces, underscores, parentheses and hyphens are allowed. The mod writes a staged native blueprint in the active player vehicle folder, reloads and counts it, then publishes it. It reads the final file again and returns a `FileId` and total block count including subconstructs. After a timeout, use `list_blueprints` with the exact name before retrying. Saving leaves other files and all baselines intact.

## Release checks

The offline suite exercises MCP discovery, approval and retry rules, parsing, clearance arithmetic, settings apply and undo on a simulated gun, plus portable compilation. The candidate still needs live solo and host/guest testing. On a copy, compare both missile banks, retune one gun and undo it, exercise AI navigation, check both broadsides, run a timed trial, save over the current design, save a separate copy, refuse a duplicate name, reload and compare each system.
