# FtD MCP 0.8.0 · Commission a live vessel

Use `list_ships` to select the unique live `shipId`. Two ships can have the same name. Run `list_resources` and `commission_ship` before installing a system. They show what the vessel can supply and which controls, links or systems need attention. All 17 new tools below use MCP. F8 continues to handle the existing voice commands and approval flow.

## Give one destroyer a brief

Pass this example to `design_brief` after checking the deck layer and ladder coordinates in `inspect_region`. Coordinates are local to the main grid. Replace the sample cells with the actual walking route.

```json
{
  "shipId": "<live ship id>",
  "mode": "set",
  "brief": {
    "vehicleProfile": "surface_ship",
    "vesselClass": "destroyer",
    "deckY": 0,
    "targetFreeboard": 1.2,
    "minimumPowerReservePercent": 20,
    "repairBots": 8,
    "primaryWeaponSlot": 3,
    "roundedHull": true,
    "preserveSymmetry": true,
    "protectedMainframe": true,
    "walkable": true,
    "clearCells": [[0, -2, 0], [0, -1, 0]],
    "limits": { "maxPumps": 1 }
  }
}
```

- Read the current brief before using `set`, which replaces it in full. Use `clear` to detach it. To copy a brief, call `design_brief` on the destination with `mode="copy"` and `sourceShipId`. Check dimensions and passage coordinates on the copy.
- Main-grid `fixedLength`, `fixedBeam`, `maxPumps` and `clearCells` constrain MCP edits. These checks use the live envelope including equipment. Other goals guide the agent through warnings and commissioning. Human edits in the game remain possible. Check walkability, hull shape and coverage yourself.
- To keep a brief across sessions, use `save_blueprint` with `confirmSave=true`. It saves over the current design unless you pass a fresh name. Check the reply for a successful brief save. The companion data is local to the blueprint path, timestamp and length under `%LOCALAPPDATA%\FtdMcp\briefs`. After spawning the saved ship, use `list_blueprints` and call `design_brief` on the new live ID with `mode="load"` and the current `fileId`. Moving or editing a blueprint can invalidate that association. Presets remain unchanged.

## Plan and inspect

For a quick check, pass `query` to `inspect_systems`. Omit it for the full report. Use `summary` for counts and gaps or combine the sections you need. For example, use `"query":"ai,helms"` to check a new mainframe, `"query":"children,weapons,ai"` for turret commissioning or `"query":"power,propulsion,trial"` for a sustained drive test. Other sections include `resources`. Follow `NextOffset` with the same query. Trial plans always include the motion window.

| Goal | Tools and checks |
|---|---|
| Check an unfamiliar part | Give `describe_block` an exact name or GUID. Use a live ship ID, grid and cell to read current settings and restrictions. |
| Align helm and navigation | Use `configure_vehicle` with the intended profile. Review the manual controller, AI manoeuvre, pathing reference and optional height targets separately. Setting a brief alone changes no hardware. |
| Replace stern drives | Use `fit_propulsion` for paired propellers. Inspect the reserve with the proposed operations in `list_resources`. Allow power for vertical stabilization. See [vehicle profiles and power](VEHICLES.md). |
| Check a taper or a radio | Use `inspect_geometry` with `image=true` for a plan, profile or section. Supply proposed placements for an overlay. Use `fair_hull` for additive, mirrored slope suggestions. Set `orientation` and `attachTo` for a connector or outward face. See [geometry](GEOMETRY.md). |
| Relocate equipment | Use `move_assembly`, `mirror_edit` or `replace_assembly` for a supported box on one grid. Choose a clear destination so the new parts can verify before removal. Overlapping moves require explicit consent to clear first and can leave gaps. |
| Reuse a subsystem | Use `capture_assembly` to review and save, `list_assemblies` to find it, then `stamp_assembly` on a live copy. See [assembly limits](ASSEMBLIES.md) for supported settings and exclusions. |

Review each proposal's warnings. Submit its `Suggested` operations through [preview and approval](LIVE-EDITING.md). Placement and configuration are separate steps. Include `editApproved=true` under the player's grant for configuration, even when tuning a newly placed part. Preserve the operation ID and poll `verify_edit` after a timeout. A native batch may apply only the valid steps. Read each result before planning follow-up work.

MCP replies omit absent optional fields. Check for a value before reading an optional field. False flags, zeroes, empty arrays and explicit nulls within native `Data` remain meaningful.

## Run a trial

1. Start `commission_ship` with `mode="baseline"` on the unmodified vessel. Poll with `mode="read"` until the sample completes. Allow at least ten simulation seconds without edits.
2. Repeat with `mode="compare"` after the change under similar conditions. Native MCP commands, including tuning and undo, clear the sample window and preserve the completed baseline. Start a fresh comparison after manual setting changes that leave the geometry unchanged. The trial is passive. Have the player operate the helm, steer to a waypoint and exercise the weapons when appropriate. Check drive response, link counts, reserve, trim and freeboard at rest and under load. A passing observation alone cannot establish steering or firing performance.
3. For quick updates call `watch_ship` again with the previous `revision`. Its last 64 samples are shared across vessels. An expired revision yields a fresh report. Use `inspect_region` for exact block differences.

## Recover after combat

Capture a healthy reference **before** combat with `restore_design`, `mode="capture"` and `confirmSnapshot=true`. Keep the returned `snapshotId`. Each reference covers one grid with up to 32,000 live anchors. Only the latest six captures remain in the session.

Use `inspect_damage` with the snapshot ID and repeat `assess_repair` after several simulation seconds to see net recovery. Missing blocks retain their captured material and structural classification for selection filters, including customized blocks that cannot be restored automatically. Ongoing hits can conceal repair work. Leave blocks queued for native repair to the game.

Use `restore_design` with `mode="plan"` and the same snapshot ID. The planner excludes verified MCP removals and replacements, occupied cells, native wreckage and unsupported components. An empty cell marked `missing_unknown` could reflect a manual edit. Review those cells individually. Only approved placements of simple structure go through the usual edit workflow. Recapture a healthy reference after intentional design changes.
