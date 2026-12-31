# FtD MCP 0.7.0 client and reliability guide

Use a matching 0.7.0 mod and companion. The local bridge and multiplayer proposal channel use protocol 7. A demo server exercises the MCP contract without controlling a vehicle.

## Choose the right starting tool

| Need | Start here | Follow up |
| --- | --- | --- |
| Check the companion, presets and loaded mod | `startup_check` | Follow `nextAction`. Refresh tool discovery after restarting the companion. |
| Identify a live copy | `list_ships` or `inspect_ship` | Keep the live ship ID. Use `inspect_systems` for child grids. |
| Find drive settings | `describe_block` and `inspect_region` | Check locks, actual control modes and local root cells. |
| Plan changes | `configure_vehicle`, `fit_propulsion` or `preview_edit` | Review the settings, linked changes, budget and permissions. |
| Submit reviewed work | `apply_edit` | Use the original operation and preview IDs. Keep submitted work under the same ID. |
| Track progress | `verify_edit` | For a short result use `summary=true`. Use `summary=false` for paged steps. |
| Read missed recoveries | `edit_status` | Keep the returned cursor for the next call with the same filter. |
| Cancel or undo | `cancel_preview` or `undo_edit` | Cancellation stops unsent work. Preview undo eligibility before reversing a group. |

## Check startup

Call `startup_check` with no arguments after connecting. It validates the local catalog even when the game is closed. The first text block and `structuredContent` contain the same report. Use `status` to decide what to do next. A successful diagnostic call can report an unavailable game.

| Status | What to do |
| --- | --- |
| `catalog_error` | Restart the companion from a fresh package folder and reconnect. Reinstall the package if the error persists. |
| `bridge_unreachable` | Start the game with the mod enabled. You can still use `list_schematics` and `review_ship` offline. |
| `unverified` | The mod replied but omitted information or rejected the check. Retry after loading finishes. If build details are missing, update the companion and reinstall its mod with the game closed. |
| `incompatible` | Close the game, extract the intended package into a fresh folder and run `Install-Mod.cmd` there. The installer reuses an existing compiled mod in the package folder. Restart both processes and reconnect MCP. |
| `designer_unavailable` | Open Neter Designer and join a team, then repeat the check. |
| `ready` | Inspect the live target before previewing. In `mode: demo`, the responding peer is simulated. |

The fingerprints identify the loaded companion and mod modules separately. They normally differ. The shared build revision covers the source files, and the catalog revision is the SHA-256 of each side's embedded fleet. A match requires the version, build label, protocol, build revision, catalog revision and preset count to agree. Unknown fields are `null`. For example, an unreachable bridge has no known mod protocol or match result.

Use a fresh folder for each upgrade. Windows keeps an active companion executable open to protect dependencies that load later. Stop old stdio processes or restart the HTTP listener itself before refreshing discovery. A new HTTP connection to the same process still uses its loaded catalog.

## Client contract

Stdio and loopback HTTP use one tool schema and one result filter. Tool discovery describes input fields, including coordinates, units, accepted choices and the purpose of approval flags. The inspection tools that also control trial state are marked as mixed operations. Use the read mode to leave a trial alone.

The first text block retains the original JSON response. For replies with `Ok`, the result also contains a compact `structuredContent` object. Rejected requests set MCP `isError` and include guidance. Check the receipt status separately. A pending or partial batch can be a successful MCP request. A timeout or unknown outcome is never permission to replay a write.

`inspect_construct` and `edit_status` include the same compatibility fields under `structuredContent.compatibility` alongside companion features. Use `startup_check` when sharing diagnostics. It omits player paths, session data and live ship details.

## Recover an interrupted upload

Look for the operation ID in `edit_status.PendingEdits`, then pass it to `verify_edit`. For `Receipt.Status: uploading`, `Staged` gives the next zero-based part and `Parts` gives the total. The structured MCP response uses `nextPart` and `parts`. A progress query does not extend the five-minute inactivity timeout.

- For manual uploads, resume at that part with the same ship, operation ID, part count and limits.
- For automatic uploads, resend the identical `preview_edit` input with the original operation ID. The companion compares the parts again.
- To discard an unfinished upload, call `cancel_preview` with the ship and operation IDs. Only include a preview ID when cancelling a completed preview or one still in preflight.

Wait for `preview` and inspect the results before applying. If the job has already been submitted, poll it and reconcile uncertain work before making further edits.

## Read completed edits

Use `Receipt.Counts` and `Receipt.Total` for plan totals. For completed live edits pass `summary: false` to `verify_edit`, then follow `NextOffset` until absent. The game checks and returns at most 16 roots per page. Each page includes its own `Receipt.Offset`. Earlier previews and archived receipts may have larger pages.

For a large undo estimate, call `undo_edit` again with the same IDs, selection and `previewOnly: true`. Set `offset` to the previous `NextOffset`. Each call rechecks eligibility. Omit both `offset` and `previewOnly` when executing the undo. A reviewed plan that changes existing work requires `editApproved: true` before any step runs. If this flag was missing, the same preview remains available for approval.

## Page large regions

On the first `inspect_region` call, omit `pageToken`. If the response includes `NextOffset`, copy it to `offset` and pass `Data.PageToken`. Keep the same ship, grid, bounds, filter and original revision until the last page. The token fixes the order of the initial result. Each subsequent page verifies the requested roots again. This avoids a full volume scan for every page.

When the selection expires or changes, restart at offset zero without a page token. A later manual edit outside the current page can leave the initial totals unchanged in that result. Use the returned `Data.Revision` for a subsequent change scan. Neither the page token nor a cached result authorizes edits.

## Approve a plan with F8

The voice companion shows the operation ID and current offer when F8 is pressed. Review the ship, number of steps, estimated materials, cost cap and any proposed adaptive limits. “Approve this ship” grants session editing for that local ship. Guest proposals need the host's specific approval. Voice approval rechecks the captured IDs after recognition. If the target becomes ambiguous, review the offers in chat. “Cancel live edit” dismisses a draft. “Revoke editing” ends the current unambiguous grant.

## Recover progress

The journal creates a durable reservation before native dispatch. A worker coalesces detached progress updates and writes a checkpoint followed by changed step records. Terminal publication replaces the checkpoint and drops the incremental data. An interrupted final record is ignored. Unfinished prior-session steps become unknown and cannot resume from a receipt. Check a recorded outcome by operation ID before considering another edit.

`edit_status` reports recent recovery details for the current actor. Call it again with the last `Cursor` as `since`, retaining a separate cursor for each filter and client. A fresh game or changed seat has a different actor. Historical receipts remain available to `verify_edit` by ID. The configured history limit bounds the in-memory report window, independently of ordinary completed receipts. Durable operation claims remain on disk to prevent replay.

`Journal` shows cumulative durable write count, delta writes, coalesced updates, bytes, total and longest write time in milliseconds, pending operations and outstanding failures. Use before and after samples from the same process. Delta timings include frame encoding. Full snapshot timings start after encoding. Neither measures native execution or frame latency.

## Multiplayer reports

The limit of 32 applies to active exchanges. Completed proposals move to a separate bounded history for late polls. A retired guest ID stays unavailable for reuse until the session resets. A guest may send at most 16 explicit operations in a 12 KiB request. The host remains responsible for the exact reviewed proposal. Guest reports contain scoped results, costs and recovery summaries. Ask the host for full details on a truncated response.
