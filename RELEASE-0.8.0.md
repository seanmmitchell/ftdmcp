# From the Depths MCP 0.8.0 RC2 (draft)

**Windows x64 • FtD 4.4.5 • protocol 7 • 52 MCP tools**

The portable ZIP includes a self-contained companion and a mod compiler. Extract it to a fresh writable folder. The installer builds the mod against your local game files. Source builds can also include a precompiled mod. Installing RC2 replaces the previous mod. Keep the old companion for rollback. Restart the companion and run [`startup_check`](CLIENT-RELIABILITY.md#check-startup) to verify the loaded builds and preset counts. The catalog includes 15 surface designs and three submarines.

## Changes in 0.8.0 RC2

RC2 keeps protocol 7 and adds one tool. RC1 and RC2 use the same protocol, so check that `matched=true` in `startup_check` after installing.

- Replacements and removals spread along a large hull can share one connectivity wait. A refused group is offered again at half the size before falling back to serial edits. See [test bulk editing](#test-bulk-editing).
- Large replies keep every object whole. The companion leaves out complete rows or lists and ends with `Truncation`, which explains how to continue. An omitted plan returns an ID for `preview_edit`. See [when a reply is too large](CLIENT-RELIABILITY.md#when-a-reply-is-too-large).
- Call `builder_guide` from any client to read the building and session guidance. Claude Code can also load it as `/ftd-builder` in this folder. The guide now asks for short, direct answers.
- Several chats can share one companion with `mcp --shared`. Plain `mcp` works as before. See [sharing one host](README.md#share-one-mcp-host-across-chats).
- The companion releases idle memory. The extracted executable is larger because its assemblies are no longer compressed inside it. The ZIP is about the same size.
- Unreviewed live edit previews expire after 30 minutes. Change `PreviewIdleMinutes` or set it to 0 to keep them. See [optional settings](#optional-settings).
- The in-game banner summarizes an offered plan without an approval prompt. Approval rules are unchanged.

## Changes in 0.8.0 RC1

- Use waitable `verify_edit` calls to reduce repeated status polling. See the [client guide](CLIENT-RELIABILITY.md).

- Use [inspect_region maps](GEOMETRY.md#find-space-with-a-saved-map) to search for empty boxes and compare snapshots across reconnects. The original detailed and selection reads remain available.

- Independent structural placements and reversible local settings such as names, weapon limits and PID gains can share one scheduler dispatch. Each still has a separate native command or setting change, verification and undo record. Overlapping footprints, dependencies, guest proposals, pumps, automatic drive setup and changes to shared systems use the serial path.
- Compare identical 96-step plans on fresh disposable copies with `MaxGroup` set to 1 and then 8. Restart after each settings change. Use `Measure-BulkEdit.ps1` with the same operations file for both runs. Test supported structural placements and name changes separately. Compare `Timing.Dispatches`, `Timing.LargestDispatch`, `Timing.FrameP95Ms`, `VerifiedRootsPerSecond` and final cells and settings. Check cancellation, one changed target and selective undo before relying on grouped behavior.

- Use `inspect_selection`, `refine_selection` and `release_selection` with selections from region or damage reads. Preview removals and replacements by ID and check the highlighted footprints in `inspect_geometry`.
- Large results now default to summaries. Clients that enumerate rows should request `detail="full"` explicitly. See the [migration guide](CLIENT-RELIABILITY.md#reuse-a-selection).
- Before release, verify expiry, edits between preview and dispatch, review prompts, guest proposals and frame time in a disposable Designer session.

## Review fixes in 0.7.0 RC4

| Area | Correction | How to check |
| --- | --- | --- |
| Interrupted uploads | Incomplete transfers appear in `PendingEdits`. Polling returns the ship, operation ID and next part. A stale preview cancellation leaves a newer upload intact. | Send part 0 of 3, then call `verify_edit`. Expect `uploading`, `Staged: 1` and no preview ID. Resume with part 1 or cancel with both IDs. |
| Cancellation | Cancel and revoke immediately mark unsent steps as cancelled. Submitted changes keep their pending status until FtD answers. | Cancel during a batch and poll immediately. Check the counts again after the submitted group settles. |
| Material shortages | The scheduler continues past unfunded steps between retries and checks higher-priority work again when the retry interval expires. | Mix expensive and affordable placements. Let the supply recover and inspect dispatch order and the final count. |
| Guest and agent reports | Guest summaries count the entire result and honor offsets. Structured MCP responses flag uncertain steps even in a partial batch. | On a guest, compare totals with and without `summary: true`. Check individual rows before planning follow-up work. |
| Undo retries | An eligibility request with an already submitted undo ID is rejected. The original submission remains safe to poll. | Submit an undo and use `verify_edit` for its result. Use a fresh undo ID for a new eligibility check. |

## Earlier fixes in 0.7.0 RC3

| Area | Correction | How to check |
| --- | --- | --- |
| Mixed plans | A missing `editApproved` holds the entire reviewed plan before any placement, ship grant or reservation. | Preview a placement and a replacement together. Omit approval and confirm neither ran. After approval, apply the same preview once. |
| Large undo previews | `undo_edit` accepts `offset` during eligibility checks. An execution request with a nonzero offset is rejected. | Follow `NextOffset` with `previewOnly: true`, then omit both fields to reverse the eligible changes. |
| Design limits | Grouped changes check their combined pump count against both the plan and current brief. Single and grouped reversals respect current protected space and drive locks. | Put two replacements under a one-pump cap. Check the final count. Reserve the cells before undo and check the protected space. |
| Plan reporting | Polling uses the receipt’s ship for approval and offer details. A completed preflight retains engineering warnings and the design brief. | Approve one copy and preview work on another. Poll by operation ID alone. Check the ship and warnings, then use `summary: false` for the first page of engineering details. |
| Recovery | Preview timeouts return the attempted operation ID for reconciliation. Pending multipart uploads delay adaptive tuning. | Check `verify_edit` with the returned ID before retrying. An ID alone does not prove the game received the plan. |

## Earlier fixes in 0.7.0 RC2

| Area | Correction | How to check |
| --- | --- | --- |
| Bulk retries | A matching first part could hide a changed last part. The companion now checks the full upload. Selector previews also have a stable operation ID before dispatch. | Resend 360 operations with a change to the last one under the same ID. Expect rejection and no new work. |
| Concurrent edits | A dependency on another cell no longer disables identity checks at the target. | Change a target after preview. Confirm unrelated edits proceed and the changed target stays intact. |
| Undo | A failed reversal protects its entire prerequisite chain. Already reversed steps are excluded from subsequent undo requests. | Edit an installed component before reversing its plan. Confirm the mount remains. |
| Propulsion | Plain main-grid propeller placement and power forecasts now use the same active minimum reserve. Replacing a drive credits the old draw once. | Set a reserve in the design brief. Compare the forecast, effective settings and power under load. Check `UnfundedPropellers`. |
| Adaptive tuning | Reconciliation recognizes an exact restoration on the original drive. Cancelling an old completed job leaves current tuning alone. | Undo temporary tuning under the active grant, save a new personal blueprint, then revoke editing. |
| Progress | Readback pages no longer overlap. Material scans resume on later ticks. Unchanged receipt rows are reused internally, and metadata-only changes survive reconnects. | Follow `NextOffset` until absent. Count distinct keys against `Receipt.Total`. |

When reading completed live jobs, `verify_edit` returns **up to 16 steps per page**. Use counts for totals. Use `summary: true` to retrieve only exceptions. Check the exact build ID `0.8.0-rc2` on both ends because these candidates use protocol 7.

## Start a test session

1. When ready, save your work, close the game and quit the old voice companion. Run **Install-Mod.cmd** from the extracted candidate folder. The installer makes a backup. See the [setup guide](README.md) for client registration.
2. Point your local MCP server at this folder’s **ftdmcp.exe** with the same stdio arguments as before. Reload the connection and open Designer. Run `inspect_construct` and `edit_status` to check that both sides report 0.8.0 and protocol 7.
3. Spawn two identical copies. Keep one untouched. Identify the other by `ShipId` and use only that ID throughout the trial. Check `list_resources`, `inspect_systems` and the design brief before changing it.

## Try propulsion first

> On this copy, inspect the helm, AI, drives, engine headroom and stability controls. Preview a full surface-ship rebalance with 20% reserve and outer propellers assisting turns. Preserve locked drives. Tell me the projected cost, remaining power and yaw assignments before applying anything.

`configure_vehicle` with `vehicleProfile` and `tuning: {}` proposes changes to existing equipment. For a new pair use `fit_propulsion`. The placement includes drive settings and differential steering. Plain main-grid propellers have single-drive defaults. Check actual settings after a frame, then test both turns, forward, reverse and sustained load with `commission_ship`. A calculated reserve can differ from live performance.

The [vehicle guide](VEHICLES.md) explains all six profiles, exclusions, power limits and bounded adaptive adjustments. Existing blueprints and assemblies receive review advice. Apply edits to the chosen live copy. Only approved work can continue without an agent. An approved adaptive policy can change power and eligible yaw within its limits after verification. It does not authorize new construction or unrestricted PID tuning.

Disconnect the client with an approved plan active and an unrelated preview waiting. Reconnect and confirm the preview stayed unsubmitted. Call `edit_status` with `since` set to the last returned `Cursor` for that ship. Read recovery reports even for corrected settings. Uncertain submissions are never automatically replayed. Revoke with `cancel_preview` using `shipId` and `revoke: true`. Revocation stops new adjustments and leaves current settings in place.

**Save through MCP to preserve the baseline.** While the policy is tracked, `save_blueprint` exports a detached baseline copy. To adopt temporary compensation, explicitly set `promoteTuning: true` with the matching `tuningRevision`. The game's own save UI can capture temporary values. Reload both versions to check settings.

## Test bulk editing

> On my test copy, select only the rubber blocks inside this region and preview replacing them with the corresponding alloy blocks. Preserve orientation and colour. Give me one plan with counts, material cost, exceptions and undo eligibility. Wait for approval.

- Start with the [selector examples](LIVE-EDITING.md). Use a single `preview_edit` with `replace`, `remove` or explicit `operations`. Use the exact installed block shapes. Each approved root is checked again. The mod uses native area erasure or armour refitting only when it can prove an exact match. Other safe groups share a connectivity wait, including targets spread along a large hull. FtD starts that check at most once per second of game time and never while paused. A refused group is offered again at half the size on the next frame and falls back to serial edits only when no pair is safe.
- The companion splits large arrays for transport. For manual staging, send consecutive zero-based `part` values, constant `parts`, ship ID, operation ID and limits, up to 256 operations per message. Staging expires after five minutes of inactivity. Review `edit_status.Capacity` first. Memory, storage, settings and other work affect admission. Guest proposals remain limited to 16 explicit steps per host review.
- Poll `verify_edit` while preparing. Review the full result with `summary: false` and follow `NextOffset`. The in-game overlay draws at most 256 cells. Apply once using the reviewed IDs, ship approval and `editApproved: true` for changes to existing work. After a timeout poll the original ID.
- Cancel midway with `cancel_preview` and the ship and operation IDs. Unsent work stops. Submitted changes settle. Check counts and read back the targets before undoing anything.
- Preview `undo_edit` with a fresh operation ID, `originalId` and `previewOnly: true`. Add `originalIds` for additional plans. For selected steps across plans use `operationId/stepKey`. Use `tuningOnly: true` for configuration steps. Native groups stay together and retained dependencies are protected. Omit `previewOnly` and `offset` to recheck current ownership and execute eligible reversals.

For timings, use **Measure-BulkEdit.ps1** in PowerShell 7.3 or later. Its default inspection is read-only. The script requires explicit switches for writes. From the package folder run

```powershell
./Measure-BulkEdit.ps1 -Executable ./ftdmcp.exe -ShipId '<id>' -ExpectedName 'Trial'
```

Use matched fresh copies, game speed, scene and load. Compare 16, 80, 150 and 256 roots against the old build. Try 360 roots on RC2. Record verified roots per second, p95 frame interval, cancelled and unknown roots, material change, untouched neighbours and journal writes. The target is double the verified throughput with no more than a 10% increase in p95 frame interval. This target has not been measured in Designer.

## Optional settings

Copy [ftdmcp.example.json](ftdmcp.example.json) to `%LOCALAPPDATA%\FtdMcp\ftdmcp.json` to override defaults. Both processes read settings at startup. Inspect effective options and warnings in `edit_status`. Frame and group budgets are targets. A native command can take longer than the budget. Set `MaxGroup` to 1 to compare serial dispatch. `PreviewIdleMinutes` (0–1440, default 30) removes unreviewed previews. Set 0 to keep them. `ResponseKiB` (8–512, default 32) limits each copy of an MCP reply. Lower it if your client still cuts results.

## Evidence and open checks

The RC2 Windows build passed 77 local checks with English speech emulation, stdio, loopback HTTP, simulated plans, the installation fixture and portable compilation. The game-linked build compiled against the installed libraries. A separate offline MCP trial placed a block, reversed it and fitted two mounts while preserving the second ship’s block count. Hosted results depend on the operating system and speech recognizer availability.

In a 360-target simulation, the scheduler preserved one changed root and dispatched 359 other targets once each. The simulation recorded 26 grouped calls. A separate mixed-plan test counted 5 checks of unavailable materials during eight independent placements, down from 40 before the fix. Newly funded high-priority work ran first after the retry interval. These results measure scheduler behavior in the fixture. Live frame times remain unmeasured.

Live trials remain open for first-frame initialization, steering direction, frame times, native refit selection, blueprint round trips, F8 and two-seat host/guest permissions. See the [checklist](PLAN.md) and [client guide](CLIENT-RELIABILITY.md). For rollback use the previous mod backup and matching previous companion together with the game closed.
