# Designer verification and design revisions

## 0.8.0 RC2

- [ ] Confirm `matched=true` in a fresh client with Designer open.
- [ ] Time replacements spread along a large hull on a disposable copy. Compare dispatches and frame intervals with RC1. Cancel midway, then undo the changes.
- [ ] Connect two chats with `mcp --shared`. Close the one that started first and confirm the other still works.
- [ ] Leave a preview unreviewed until it expires and confirm a new preview works.

## 0.8.0 RC1

- [ ] Check waitable verification, grouped placement and configuration, and occupancy maps after reconnecting to a disposable Designer ship.

## 0.7.0 RC5

- [x] Check 52 tools over stdio and HTTP, including `builder_guide`, `startup_check` and the three selection tools. Compare a frozen selection against explicit cells through preview using the 480-beam fixture.
- [x] Compile the current-ship lookup and native save-over against the installed game. Run the save rules on temporary files with the offline fixture.
- [ ] Check `CurrentShip` in build mode, looking at a ship, beside one of two ships and with an enemy closest.
- [ ] On a disposable ship, edit and save over its design twice. Check the version, `.blueprint_backup`, docked drones and a design in a subfolder. Load an older copy and check that saving is refused.
- [ ] Spawn a preset under the name of an existing design. Check that saving is refused, then save with a fresh name and check that the ship takes it. Repeat as a multiplayer host, where ships arrive later, and after saving the new ship in the game's own screen.
- [ ] Measure live selection capture, refinement, overlay, dispatch and readback costs on a disposable ship. Include guest and host approval checks.

## 0.7.0 RC4

Use the [candidate guide](releases/0.8.0.md) and disposable copies in Designer. This is a staged build for player testing.

- [x] Compile against the installed 4.4.5 libraries. Check 48 tools, startup diagnostics over stdio and HTTP, all 18 presets, linked plans, partial cancellation, grouped undo, recovery reporting and six-profile tuning calculations offline.
- [ ] Run `startup_check` from a fresh client at the game menu and again in Neter Designer. Check for `designer_unavailable` followed by `ready` with the same mod fingerprint.
- [ ] Measure replacement and erasure on matched copies. Check unrelated blocks, connectivity, material totals and undo ownership.
- [ ] Check initial drive settings and differential turns under load. Compare the six profiles on representative vehicles.
- [ ] Test loss of the agent connection, recovery reports, adaptive policy limits and baseline versus promoted blueprint saves.
- [ ] Test two-seat building, permissions, duplicate requests, late replies and 33 consecutive guest proposals.

## Earlier releases

## 0.6.0 candidate

The Windows package targets FtD 4.4.5 and protocol 6. The companion and mod must match. Use [the engineering guide](ENGINEERING.md) and disposable copies for live testing.

- [x] Compile the mod against the installed game libraries. Discover 46 tools in both MCP transports and run the offline simulations, geometry, control, edit planning, recovery, installation and Windows speech checks.
- [ ] In solo Designer, create two Gale copies. Give only one a brief. Verify a reserved ladder cell stays clear, copy the brief explicitly to its sibling, then save and reload a personal copy and its local brief.
- [ ] On the first copy, compare the manual helm and AI manoeuvre against the surface ship profile. Check a waypoint, reverse, a sustained turn and slot 3. Repeat with a non-ship profile on a suitable vehicle. Check observed power against the fitted drives at full throttle.
- [ ] Compare plan and section images to the game. Place outward-facing tiles and an attached transmitter. Check channel and link state. Move a supported assembly, interrupt a copy and verify the original survives. Mirror and stamp the approved result. Verify slope placement and propeller clearance.
- [ ] Capture a baseline. Remove one block through MCP and damage a second area in combat. Check queued native repairs, health and recovery estimates. Verify suggestions omit intended removals. Inspect every unknown loss before authorizing structural repair.
- [ ] Repeat on matching host and guest builds. Check host decisions, per-ship permissions, stale source guards, unrelated concurrent edits, changing materials, reconnects, delayed receipts, safe undo and the previous protocol's rejection. Confirm that both clients see the same final blocks and settings.

## Earlier release notes

## Protect the baseline

The embedded starting schematics are read-only reference designs. A request for a new ship produces an independent draft and a new preview ID. Spawning creates a separate game construct. Save a personal blueprint in Designer to keep it after the session. Neither editing a ship nor reviewing a proposed change should write to the fleet catalogue.

For a new project, record the source preset and revision or identify a scratch build. Keep fixed requirements separate from preferences. Preserve requested dimensions, pump limits and mounting space during review. A suggested performance improvement is optional and must respect those constraints. If requirements conflict, show the conflict and preserve the last valid design.

## Verified with the earlier 0.2.0 demo

- [x] Compile and load the plugin with From the Depths 4.4.5 and inspect the solo Neter Designer session.
- [x] Generate all 15 presets and enlarged copies. Check connectivity, compartment seals, one air pump, pad clearance, symmetry and mass distribution. Check that changes to copied dimensions, width samples and pad objects leave the catalogue intact.
- [x] Preview, resize and spawn Mistral through the native blueprint path. The initial hull developed a severe list. The revised 109 × 17 m ship has a metal bottom and lead keel, one pump and no PID. In the repeat solo test it floated upright. Its estimated mass center moved from about 2 m to 5.15 m below the deck.
- [x] Test MCP discovery and inspection over loopback HTTP. Exercise the build cycle over stdio with a demo board. Reject a 19 m beam when the brief fixes the beam at 17 m, retain the valid preview and reject stale confirmation.
- [x] Load the English recognizer, emulate all 15 starter requests and initialize the F8 companion with spoken feedback.

## Working baseline · 0.3.0

The Windows fleet release is the reference build for From the Depths 4.4.5. Its archive is `FtdMcp-0.3.0-fleet-win-x64.zip` with SHA-256 `09D3E76F291449C0155BBBAD8C546086AEE643B7ECDA8F156636A51A02855766`. The matching project snapshot is `FtdMcp-0.3.0-fleet-source.zip`.

- [x] Install the matched mod and companion. Confirm 14 tools and 15 original names over local stdio.
- [x] In solo Designer, preview a saved personal frigate alongside four preset copies with the explicit override. Replace the preview with two sleek frigates and verify separate IDs, 851 blocks, two fuel engines and four propulsion modules on each.
- [x] Select one frigate by ID, preview a foredeck and arm the native prefab. Final placement and undo still need verification.

## Naming update · 0.3.1

0.8.0 replaces this rule. Preset names come from `fleet/designs.json` and only label the baselines. A new ship gets its own name unless the player asks for the preset's. Resizing and cloning keep the name. A preview position and a live ship ID distinguish copies. Existing live ships and personal saves keep their names.

## Offline checks

- [x] Compile against the installed 4.4.5 game assemblies. Test the installer and backups against a temporary player folder.
- [x] Generate 15 rounded and equipped copies and 15 larger variants. Check hull and slope geometry, walkable clearance, helm access, machinery, fuel placement, propeller support and reserved pad space. Recheck that the reference data remains unchanged.
- [x] Test fleet spacing, same-name IDs, targeted edits, snapshots, stale requests, search, paging and per-ship requirements on isolated boards. Use two clients on one bridge to check that a locked beam survives a request from the other seat.
- [x] Check discovery of all 14 tools over stdio and HTTP. Run a demo fleet workflow including one-call ship selection and deck preview. Check Windows speech commands using emulation.
- [x] Feed synthetic roll, pitch and supply readings into the short trial. Check that a block-count change resets the sample.

## Remaining live checks

- [ ] After a planned upgrade, verify that F8 and MCP both produce two ships with separate names, neither of them Sirocco, and the second ship can be targeted separately.
- [ ] Spawn an equipped Mistral in open water. Check both engines, material supply, power production and consumption at full throttle, rudder direction, speed, and acceleration. Walk from the aft deck to the helm and down the hatch. Check pump sealing after closing the hatch.
- [ ] Compare two Siroccos with the same name and different lengths. Confirm unique ShipIds, compare a saved personal copy and a live copy, select one by ID and verify that the other keeps its block count. Recheck the source save. Move another vehicle into a pending berth and verify rejection.

- [ ] Verify speech with the player’s microphone, including ambient game sounds, corrections and cancellation.
- [ ] Float-test all 15 equipped surface ships. The earlier upright result was for the bare Mistral only. Record loaded draft, list, pitch, wave response and recovery. Retest after fitting equipment or piercing the deck. Track pump count and active controls separately.
- [ ] Check Bora, Flint and Dipper in Designer. Verify the two stern screws and four vertical propellers, trim pump buoyancy, then test diving, holding depth and surfacing with the submarine profile.
- [ ] On a disposable hull with mirrors off, compare the proposed deck to the native prefab for each marker direction. Confirm attachment, facing and block count after one click.
- [ ] In multiplayer Designer with matching mods, test a guest spawn and a host spawn. Verify both see one identical construct and a denied spawn causes no local change. Check server permissions and acknowledgements.
- [ ] Place a guest beam at the bow while a host works at the stern. Swap roles and repeat with two beams. Fill a pending cell from the other seat. Test invalidation, mirror behavior, ownership, native undo, disconnects and rejoining.

## Earlier design goals and remaining work

1. Store projects separately from built-in templates, with a user-selected name, original source, requirements, current revision and accepted test results. Bring scratch builds into the same review process. Carry preview requirements into saved projects, restarts and manual edits.
2. Compare live geometry and trial readings with a measured load distribution. Distinguish steady list from oscillating roll and fore-aft trim from flooding. Validate the estimates on loaded ships.
3. Preview the smallest correction that satisfies the brief. Try symmetric load distribution and low ballast before adding control systems. Check compartment integrity and reserve buoyancy. Consider a PID only if the design has suitable actuators and the user’s brief allows it.
4. Show an explicit block and performance comparison, preserve a rollback copy, ask before changing a hard requirement and validate a confirmed change in the same conditions. Keep the previous revision if results regress. Never write repairs back to the starting presets.
