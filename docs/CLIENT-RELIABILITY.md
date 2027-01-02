# FtD MCP 0.8.0 client and reliability guide

Use a matching 0.8.0 mod and companion. The local bridge and multiplayer proposal channel use protocol 7. A demo server exercises the MCP contract without controlling a vehicle.

## Choose the right starting tool

| Need | Start here | Follow up |
| --- | --- | --- |
| Check the companion, presets and loaded mod | `startup_check` | Follow `nextAction`. Refresh tool discovery after restarting the companion. |
| Identify a live copy | `list_ships` or `inspect_ship` | Keep the live ship ID. Use `inspect_systems` for child grids. |
| Find drive settings | `describe_block` and `inspect_region` | Check locks, actual control modes and local root cells. |
| Plan changes | `configure_vehicle`, `fit_propulsion` or `preview_edit` | Review the settings, linked changes, budget and permissions. |
| Submit reviewed work | `apply_edit` | Use the original operation and preview IDs. Keep submitted work under the same ID. |
| Track progress | `verify_edit` | Use `detail="summary"` for counts, `exceptions` for problems or `full` for paged steps. |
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

Stdio, [shared stdio](../README.md#share-one-mcp-host-across-chats) and loopback HTTP use one tool schema and one result filter. Tool discovery describes input fields, including coordinates, units, accepted choices and the purpose of approval flags. The inspection tools that also control trial state are marked as mixed operations. Use the read mode to leave a trial alone.

The first text block retains the original JSON response unless it exceeds the [size limit](#when-a-reply-is-too-large). For replies with `Ok`, the result also contains a `structuredContent` object with compact status fields and the same original response under `reply`. Clients that show only structured output can read ship rows, `Data`, `Suggested` and receipts there. Rejected requests set MCP `isError` and include guidance. Check the receipt status separately. A pending or partial batch can be a successful MCP request. A timeout or unknown outcome is never permission to replay a write.

`inspect_construct` and `edit_status` include the same compatibility fields under `structuredContent.compatibility` alongside companion features. Use `startup_check` when sharing diagnostics. It omits player paths, session data and live ship details.

## Reuse a region map

Check `startup_check.companionFeatures` for `regionMaps` and confirm matching builds. Use [saved occupancy maps](GEOMETRY.md#find-space-with-a-saved-map) to search empty space, export selected root columns or compare a previous scan by ID across client reconnects. The text response includes the full mask under `Data`. Structured output includes `snapshotId`, `revision`, `expiresUtc`, `shipId`, `grid`, `occupied`, `total` and the optional `fitCount`.

## Reuse a selection

Use the RC2 companion and mod together. Check `startup_check.companionFeatures` for `reusableSelections` and `resultDetail`. Confirm `matched=true` and `status="ready"` before a live preview. The live Designer supplies the selections. The demo supports discovery and simulated receipts.

1. Call `inspect_region` with `{"shipId":"ship","min":[0,0,0],"max":[95,19,0],"query":"metal beam"}`. Large results include `Selection.SelectionId` in text and `selectionId` in structured output. Add `"detail":"summary"` to get an ID even for a small or empty result.
2. Use `refine_selection` with the original ID and the following filter. Each box excludes every beam it touches, even when the anchor lies outside. Put the boxes in `filter.exclude`. Both `refine_selection` and `preview_edit` reject unknown top-level arguments.

   ```json
   {
     "shipId":"ship",
     "selectionId":"sel_A",
     "filter":{"exclude":[
       {"min":[11,2,0],"max":[16,4,0]},
       {"min":[59,11,0],"max":[64,13,0]}
     ]}
   }
   ```

3. Check the new ID with `inspect_selection` and `{"shipId":"ship","selectionId":"sel_B","sample":3}`. In `inspect_geometry`, pass that ID with a plan, profile or section. The separate mask uses `*` for members and `!` for exceptions. The image uses white and pink. Clipping never trims membership.
4. Use `preview_edit` with `{"shipId":"ship","replace":{"selectionId":"sel_B","withBlock":"<installed GUID>"}}` or `"remove":{"selectionId":"sel_B"}`. Review the operation before applying. An ID confers no permissions. Guest proposals still require explicit operations.

`inspect_damage` also creates selections. Destroyed blocks and missing baseline anchors remain distinct read-only entries. For an all-grid survey, choose one `filter.grid` before spatial filtering or editing. Local coordinates are inclusive. A `bounds` filter matches any occupied cell unless `fullyContained=true`. A source region that clips a block requires a fresh, wider scan before editing. Other filters include `kind` (`blockRoot`, `destroyed` or `missing`), exact `block` name or GUID, `material` (native armor material or `unknown`), `structural`, `rotation`, `minimumHealthPercent`, `excludeProtected` (reserved passages and locked drives) and `validOnly` (drop current exceptions). To combine two compatible selections, use `mode` of `union`, `intersection` or `subtract` with `otherSelectionId` in place of the filter.

IDs belong to the current Designer builder and live ship. Clients reconnecting to the same session share them. A builder change, session reset or reload invalidates them. Each expires five minutes after creation. The store holds up to 24 sets or 196,608 footprint cells, evicting older sets first. Each set is limited to 8,192 members and 65,536 footprint cells. A larger result gets no partial ID. Narrow the search or page the original tool with `detail="full"`. The existing native edit limit of 8,192 occupied cells still applies.

New matches never join an existing set. A changed or replaced member blocks preview. Reinspect exceptions, explicitly refine or search again. Use `release_selection` with the ship and selection IDs to free a set early. Derived sets and reviewed previews keep their own lifetimes. Preview retries reuse the frozen plan. Dispatch still checks each target.

## When a reply is too large

Clients cut long tool results at an arbitrary character, often inside an object. The companion therefore keeps each copy of a reply under `ResponseKiB` (default 32, range 8–512) by leaving out complete rows or complete lists. It never shortens a value or a row to fit. A trimmed reply ends with `Truncation`, repeated as the last field of `structuredContent`:

```json
"Truncation": {
  "Error": "Response limit reached. Every object shown is complete.",
  "LimitBytes": 32768,
  "Omitted": [ { "Path": "Suggested", "Returned": 0, "Total": 300, "SelectionId": "plan_A" } ],
  "NextAction": "Pass the plan's SelectionId to preview_edit as selectionId, or page it with inspect_selection."
}
```

- **Paged rows.** The reply keeps the first rows and moves `NextOffset` to the first omitted row. Follow `NextAction`. Lists that share an offset, such as the sections of `inspect_systems`, keep the same number of rows.
- **Other lists.** A list that cannot be paged, such as `Suggested`, is removed completely and saved. A missing field named in `Omitted` does not mean there was nothing to report. Page it with `inspect_selection` using the ship and the `SelectionId`.
- **Plans.** Call `preview_edit` with `{"shipId":"ship","selectionId":"plan_A"}` to preview every saved step in order. The usual review, permission and target checks apply. A plan cannot be refined or used as a block selection because its steps can depend on each other.
- **Outcome.** `Ok` and `isError` keep their original meaning. `safeToReplay`, warnings and uncertain counts describe the complete reply, including omitted rows. Never resubmit an edit because its reply was trimmed.
- **Oversize.** If one object exceeds the limit alone, it is sent whole and `Truncation.Oversize` says so.

Saved lists stay in the companion process for five minutes. It holds up to 24 lists or 8 MiB and evicts the oldest first. They do not survive a companion restart. Use `release_selection` to free one early. `list_schematics` and `startup_check` are short and are not limited.

## Choose response detail

The default `auto` view summarizes more than one page or more than 16 KiB of encoded inline data before pagination. The configured page defaults to 24. Live readback caps pages at 16 and damage reads at 24. Size checks use game-side JSON for inspection data and serialized receipt and plan data for edits. Transport envelopes, warnings and metadata can add bytes.

| Mode | Use |
| --- | --- |
| `summary` | Read totals, reason counts and at most three exception examples. |
| `exceptions` | Page affected rows only. Repeat the returned `viewRevision` on subsequent calls. Restart at offset zero if it changes. |
| `full` | Read detailed pages with `NextOffset`. This also requests current readback for eligible completed live steps. |

Text uses `Display` and structured output uses `detailUsed`, `total`, `returned`, `detailsOmitted`, `exceptionTotal` and `readTool`. Totals cover the whole set. `liveReadback` indicates that the page attempted fresh checks. Read each step's current status. For omitted rows call `inspect_selection` by ship and selection ID or `verify_edit` by operation ID. For an unsubmitted undo estimate repeat `undo_edit` with `previewOnly=true`. Changing the display never requires another write.

Clients previously relying on omission to enumerate rows should explicitly request `detail="full"` from the first page. Legacy region page tokens and positive offsets still request pages. Explicit `verify_edit(summary=true)` and `summary=false` retain their original behavior. Choose either `summary` or `detail`. With neither, `CompactProgress=true` prefers summaries for progress reads. For large exception lists use `detail="exceptions"`, even if the first summary contains only a few examples.

## Recover an interrupted upload

Look for the operation ID in `edit_status.PendingEdits`, then pass it to `verify_edit`. For `Receipt.Status: uploading`, `Staged` gives the next zero-based part and `Parts` gives the total. The structured MCP response uses `nextPart` and `parts`. A progress query does not extend the five-minute inactivity timeout.

- For manual uploads, resume at that part with the same ship, operation ID, part count and limits.
- For automatic uploads, resend the identical `preview_edit` input with the original operation ID. The companion compares the parts again.
- To discard an unfinished upload, call `cancel_preview` with the ship and operation IDs. Only include a preview ID when cancelling a completed preview or one still in preflight.

Wait for `preview` and inspect the results before applying. If the job has already been submitted, poll it and reconcile uncertain work before making further edits.

## Read completed edits

Use `Receipt.Counts` and `Receipt.Total` for recorded plan totals. Structured `readbackCounts` covers only the fresh checks on this page. If those checks disagree with the receipt or are incomplete, inspect `CurrentStatus` and `CurrentMessage` before proceeding. A fresh reading preserves the historical outcome. Never replay an uncertain edit.

For completed live edits pass `summary: false` to `verify_edit`, then follow `NextOffset` until absent. The game checks and returns at most 16 roots per page. Each page includes its own `Receipt.Offset`. Earlier previews and archived receipts may have larger pages.

For a large undo estimate, call `undo_edit` again with the same IDs, selection and `previewOnly: true`. Set `offset` to the previous `NextOffset`. Each call rechecks eligibility. Omit both `offset` and `previewOnly` when executing the undo. A reviewed plan that changes existing work requires `editApproved: true` before any step runs. If this flag was missing, the same preview remains available for approval.

## Page large regions

For explicit region pages use `detail="full"` from the first `inspect_region` call and omit `pageToken`. If the response includes `NextOffset`, copy it to `offset` and pass `Data.PageToken`. Keep the same ship, grid, bounds, filter and original revision until the last page. The token fixes the order of the initial result. Each subsequent page verifies the requested roots again. This avoids a full volume scan for every page.

When the selection expires or changes, restart at offset zero without a page token. A later manual edit outside the current page can leave the initial totals unchanged in that result. For a subsequent change scan pass the returned `Data.Revision` or `Selection.Revision`. Selection reads and automatic scans reject an unavailable revision. Omit it to start a new search. Neither the page token nor a cached result authorizes edits.

## Approve a plan with F8

The voice companion shows the operation ID and current offer when F8 is pressed. Review the ship, number of steps, estimated materials, cost cap and any proposed adaptive limits. “Approve this ship” grants session editing for that local ship. Guest proposals need the host's specific approval. Voice approval rechecks the captured IDs after recognition. If the target becomes ambiguous, review the offers in chat. “Cancel live edit” dismisses a draft. “Revoke editing” ends the current unambiguous grant.

## Recover progress

The journal creates a durable reservation before native dispatch. A worker coalesces detached progress updates and writes a checkpoint followed by changed step records. Terminal publication replaces the checkpoint and drops the incremental data. An interrupted final record is ignored. Unfinished prior-session steps become unknown and cannot resume from a receipt. Check a recorded outcome by operation ID before considering another edit.

`edit_status` reports recent recovery details for the current actor. Call it again with the last `Cursor` as `since`, retaining a separate cursor for each filter and client. A fresh game or changed seat has a different actor. Historical receipts remain available to `verify_edit` by ID. The configured history limit bounds the in-memory report window, independently of ordinary completed receipts. Durable operation claims remain on disk to prevent replay.

`Journal` shows cumulative durable write count, delta writes, coalesced updates, bytes, total and longest write time in milliseconds, pending operations and outstanding failures. Use before and after samples from the same process. Delta timings include frame encoding. Full snapshot timings start after encoding. Neither measures native execution or frame latency.

## Multiplayer reports

The limit of 32 applies to active exchanges. Completed proposals move to a separate bounded history for late polls. A retired guest ID stays unavailable for reuse until the session resets. A guest may send at most 16 explicit operations in a 12 KiB request. The host remains responsible for the exact reviewed proposal. Guest reports contain scoped results, costs and recovery summaries. Ask the host for full details on a truncated response.
