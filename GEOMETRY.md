# Inspect and fair a live hull

`inspect_geometry` reads a single native grid without moving the player camera. Use `list_ships` to get the live ID. For a turret or another subconstruct, pass its `grid` from `inspect_systems`. All coordinates belong to that grid.

## Start with the stern

```json
{
  "shipId": "<live ID>",
  "view": "plan",
  "min": [-9, -7, -40],
  "max": [9, -3, -24],
  "image": true
}
```

The tool returns text and an optional PNG image in the same MCP result. Omit both bounds to inspect the entire grid when it fits. Each inclusive box can cover up to 65,536 cells with a maximum of 256 m along each axis. Offset pages through component bounds. Leave `image` off when paging text.

| View | Right | Top | Looking from | Slice by fixing |
|---|---|---|---|---|
| plan | starboard | bow | above | Y |
| profile | bow | above | starboard | X |
| section | starboard | above | bow | Z |

For a cross-section at the propellers, choose `section` and set both Z bounds to the same station. Positive X is starboard. Positive Y is up. Positive Z is forward.

The text projection shows the nearest occupied cell along each ray. It reserves the entire cell even for a slope. The PNG draws the installed items' static native meshes with their live local rotations. Blue identifies structural blocks, turquoise slopes, gold equipment, green drives and rudders, and red destroyed blocks. Violet identifies proposed additions. The rendering omits paint, decorations, animated parts and other grids. Keep the full depth of a large block inside the box for its complete silhouette.

Geometry is bounded to keep the game responsive. The image falls back to cell footprints for missing or oversized meshes or after 48,000 triangles or four million raster samples. `NativeMeshBlocks` and `FootprintFallbacks` report coverage. Smaller boxes help when detailed machinery dominates the image. Grid surveys accept up to 200,000 blocks.

## Read the survey

- `ExposedFacesWithinRegion` counts faces bordering empty cells inside the box. Include one extra layer of air around the region of interest. `SurfaceXYZSignedAxis` samples use X, Y, Z and a face index (±1 along X, ±2 along Y, ±3 along Z).
- `HullOutline` lists the outermost structural X coordinates at each station starting at `FirstZ`. `BendsXZDelta` records X, Z and the change in lateral slope across three successive stations. Higher absolute changes indicate sharper bends in the voxel outline. Use a one-layer Y slice to inspect a particular waterline.
- `SquareShoulders` and `ShoulderSamples` flag abrupt changes in the horizontal outline. `HullAsymmetricPairs` compares opposing structural cells around `centerX` (default zero).
- `PossibleSingleCellGaps` identifies empty cells between opposing hull surfaces. Vent holes and useful access openings can also appear here. Use pump and damage readings to assess leaks.
- `TwoMetreHeadroom` counts two empty cells above a structural floor. Check the path separately with slices and `inspect_region` when keeping a ladder or passage clear.
- `Components` gives the occupied bounding box of each non-hull block or wreck. Drive and rudder clearance reserves eight cells behind each occupied cell. Use native system checks for propulsion performance and `check_weapons` for moving turrets.

## Preview a taper

Call `fair_hull` with the full beam of the main grid and restrict Y and Z to the area of interest. Include the wider end of each shoulder.

```json
{
  "shipId": "<live ID>",
  "min": [-9, -7, -40],
  "max": [9, -3, -24],
  "centerX": 0,
  "material": "alloy",
  "transitionLength": 4
}
```

The planner adds pairs of mirrored metal or alloy slopes up to four metres long along the bow or stern. It looks for matching one-cell steps with continuous structural backing. It leaves occupied cells, destroyed blocks, nearby equipment, drive clearance, decoration anchors and enclosed spaces alone. It returns up to 32 candidate pairs. Existing work is never cut back. An asymmetric hull, an occupied shoulder or an already faired surface may have no suitable pair.

1. Pass `Suggested` as `operations` to `inspect_geometry` in the same bounds. Compare `Rows` and `Survey` with `Proposed`. The optional image includes the new pieces. This comparison accepts up to 256 place operations covering 8,192 cells on the inspected grid. It assumes current live attachment targets. Other edits use `preview_edit`.
2. Submit `Suggested` to `preview_edit` with the same ship and requirements, review constraints and check moving-part clearance. Follow the [live editing workflow](LIVE-EDITING.md) for approval and verification.
3. Reinspect both sides. If the game accepts only some placements, review the receipt before planning another pass. Pairing during planning does not guarantee atomic execution during combat.

## Select a functional face

For `place`, `replace` and eligible `rotate` steps, choose one of these forms in place of numeric `rotation` or explicit `facing`.

| Setting | Effect |
|---|---|
| `"orientation":"connector"` | Rotates a block with a single attachment face toward a neighbouring support. |
| `"orientation":"outward"` | Points the front (+Z) away from the backing cell, useful for standard ERA tiles. |
| `"orientation":"port"` | Points local +Z to port. Other choices are starboard, forward, aft, up and down. |

Specify an adjacent live `attachTo` coordinate for a reliable backing direction. Without it, opposed neighbours cancel and one unopposed face must remain. Explicit rotations still provide roll control and exact slope alignment. The game can lock the rotation of some items.

For a transmitter one cell forward of a live mainframe, the connector should face aft. This is an example step for `preview_edit`.

```json
{
  "key": "radio",
  "action": "place",
  "block": "Wireless Transmitter",
  "cell": [0, -3, 5],
  "orientation": "connector",
  "attachTo": [0, -3, 4]
}
```

Verify actual links with `inspect_ai` after the network settles. Correct orientation alone cannot establish wireless channel compatibility.
