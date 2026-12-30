# Assembly editing in 0.7.0

These tools plan edits on a live team ship. The 15 baseline designs stay unchanged. Only the confirmed capture writes a new file to your local MCP library.

| Tool | Inputs and result |
| --- | --- |
| `move_assembly` | Select a box with `min` and `max`. Translate its minimum corner to `destination`. Hardware, supported settings, colour indices and native orientations travel together. |
| `mirror_edit` | Reflect a live box or independent proposed placement operations across a local X plane. Returns the reflected side only. `planeX` defaults to zero and accepts half metres. |
| `replace_assembly` | Replace a selected box with a `block` and optional `rotation` and `settings`, or with a saved `assembly`. Specify a destination even when the footprint changes. Replacement uses the new configuration. |
| `capture_assembly` | Inspect a box on your own craft. After approval of its name and selection, repeat with `confirmSave=true` to create a local subsystem file. |
| `list_assemblies` | List local names with any live team ship ID. Optionally filter by `query` and page by `offset`. |
| `stamp_assembly` | Supply a saved `name` and `destination` to plan a copy on this ship or another ship. |

## Example workflow

Use `inspect_region` on the selected ship first. The example below assumes a three-block radio assembly, an adjacent support at its destination, and no unrelated blocks in the selected box.

```json
{
  "shipId": "<live ship>",
  "grid": "main",
  "min": [0, -3, 3],
  "max": [0, -3, 5],
  "destination": [0, -3, -8]
}
```

1. Call `move_assembly` with those arguments. Inspect `ClearsFirst`, `ConfigurationCount` and every suggested step.
2. Submit `Suggested` unchanged as `operations` to `preview_edit` on the same ship. Keep the generated operation ID and preview ID. Poll `verify_edit` while preparing.
3. Review material cost, support, access, attachment faces and any deferred checks. Use the normal player-approved `apply_edit` process including `editApproved=true` for changes to existing work. Verify the original receipt after a delayed reply.
4. Inspect the completed region and use `inspect_ai`, `inspect_systems` or `check_weapons` to verify links and system performance. A placed transmitter can still be on the wrong channel for its new ship.

For reuse, supply the same original box to `capture_assembly` with a name instead of a destination. The library stores offsets from the selected minimum corner in `%LOCALAPPDATA%\FtdMcp\assemblies`. Choose fresh names. The library never overwrites files. A stamp restores palette indices, which can display different colours on a ship with a different palette.

## Placement and safety

- Select 1–80 whole blocks within 8,192 cells on one existing grid. Empty space in the box is allowed. Verify the selection before applying, as every block inside it participates. Child-grid roots, partial blocks, damaged remnants, decorations and arrays spanning different grids are refused.
- The planner uses rotated attachment and support faces to order construction. It checks occupied footprints including multi-cell parts. Native placement, permissions, material checks and removal connectivity still decide whether an edit can run.
- Copy-first moves require independent destination support. Every new placement and supported configuration must verify before any old part is removed. The removal guard checks the live source identity and tracked settings at dispatch. Plan guarded moves and replacements on the host to keep source identities valid. Guest proposals for unguarded copies still need host approval.
- Overlapping footprints require explicit `allowClearFirst=true` to get a removal-first plan. These operations are **not atomic**. A conflict, interrupted connection, shortage or failed native check can leave a gap or partially installed copy. Prefer empty destinations and save a separate blueprint before a risky change. Never replay an uncertain result.
- Native reflection selects paired slope variants, adjusts asymmetric anchors and rotates each block. The planner verifies the occupied cells against the geometric reflection. It mirrors horizontal aiming, preferred side and manual yaw, roll and lateral responses. Automatic propulsion axes are recalculated by the game.
- Portable settings include exposed controller, radio, drive, PID, weapon and selected ship manoeuvre or circle behaviour settings. Extra AI routines, externally bound ammunition intakes, launchpads, locked controls, face overrides and unsupported blocks with custom native data can prevent capture. The library stores supported settings and block IDs only. It does not transfer damage, ammunition contents, active orders, runtime controller history or complete game save state.
