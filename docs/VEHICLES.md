# Vehicle controls and power in 0.8.0

`configure_vehicle` and `fit_propulsion` are read-only planners for one live vehicle. Inspect `Warnings`, `Issues` and `Suggested` before sending the operations to `preview_edit`. Apply a reviewed preview under the usual ship approval. Use `verify_edit` for pending receipts and inspect the actual systems after the game has rebuilt their connections. Presets retain their original definitions.

## Select a vehicle profile

Call `configure_vehicle` with the live ship ID. When there are multiple main-grid helms or mainframes, supply the relevant `controllerCell` or `mainframeCell` to include that block in the proposal. Other blocks keep their settings.

```json
{
  "shipId": "<live ship id>",
  "vehicleProfile": "surface_ship",
  "settings": { "movement": "Fleet", "allowReverse": "true", "waterDepthRequired": "10" },
  "targetFreeboard": 1.2,
  "deckY": 0
}
```

| Profile | Standard helm | AI manoeuvre | Pathing reference |
|---|---|---|---|
| surface_ship | waterSimple | ship | OnWater |
| hydrofoil | waterSimple | ship | OnWater |
| submarine | air | six_axis | Above |
| aircraft | air | airplane | Above |
| hovercraft | air | hover | Above |
| land | waterSimple | land | OnLand |

The standard helm accepts two native input modes. The air mode allows full-axis input. It does not itself select an aircraft AI. Override the suggested mode with `manualController`. Any missing equipment needs separate installation. The tool never issues movement or fire orders.

An initial manoeuvre change includes an altitude envelope. Review the proposed limits for the map and vehicle. In particular, the submarine profile starts with a 5–50 m submerged band and 5 m terrain clearance. Hydrofoils start with hover allowed. Repeating a profile retains existing manoeuvre tuning. AI overrides use string values from `inspect_ai`. A new AI routine changes the ship's installed packages and needs a reviewed preview. Movement and combat behaviour remain as configured unless included in `settings`. Use `inspect_ai` with a mainframe cell to select another installed routine by ID or create a supported manoeuvre or circle behaviour.

If the installed AI routines change after preview, inspect the mainframe again and review a new preview. An approved switch to an existing routine cannot authorize installing a missing package.

Optional `targetFreeboard` proposes overrides on unlocked general-purpose PIDs surveyed on the main grid, limited to existing sea-level or wave-height inputs paired with vertical propulsion, air-pump fraction or hydrofoil-angle outputs. It converts the desired height of the deck's top face to centre-of-mass height for an upright ship. A local deck layer at zero with the mass centre at −3.5 m and 1.2 m target gives −2.8 m. Explicitly review each PID before applying. This preserves gains, input references and output signs. Check actuator authority, waves and the resulting motion with `commission_ship`.

## Match propulsion to engine power

Example for a pair anchored three cells to either side of the centreline on a clear stern.

```json
{
  "shipId": "<live ship id>",
  "cell": [3, -6, -37],
  "diameter": 3,
  "circular": true,
  "centrelineX": 0,
  "reservePercent": 20
}
```

The cell is the starboard root. The 2 m propeller uses its lower-left cell, so the mirror calculation includes a one-cell offset. The planner checks a clear footprint, an attachment ahead of each hub and eight metres of wash behind the full footprint. It reports an above-water hub as a warning. The game still checks physical placement and ownership during preview.

Omit `powerScale` to budget the new pair and eligible existing forward drives together. The existing bank keeps its relative power distribution where possible. Specifying a pair scale can reduce the available share for the old drives. Review the whole proposal. An infeasible pair returns issues.

The planner sets power, manual main and forward axes, and differential yaw in the placement operation. The outermost lever gets the strongest steering contribution. Stacked drives share that station's share. Set `yawAssist` from 0 to 1, default 0.5. A plain main-grid propeller placement without settings also gets a power estimate and steering defaults, calculated for that single placement. Use the pair planner to budget both sides together.

Plain main-grid propeller placements and replacements respect the minimum power reserve in the active design brief. Without a brief the default single-drive calculation uses all available headroom. The forecast reports `UnfundedPropellers` when a default drive cannot be fitted within the reserve. Explicit scales remain agent choices. Check the warnings before applying.

The mod tries to apply these settings immediately after native placement. It verifies them on a later frame and may retry once on the same confirmed drive. A partial receipt requires review. Check the observed settings and power under load. The game can initialize blocks asynchronously, so transient maximum draw still needs live measurement.

The full-drive estimate uses installed propeller thrust and scale plus the game's nonlinear power factor. At standard 4.4.5 settings a 3 m propeller draws 67.5 at scale 1 and 405 at scale 4. A pair can therefore request 810 before accounting for vertical thrust and other systems. `list_resources` with proposed operations reports the projected reserve in `Forecast.FullDrive`. Use operations in planned execution order. A dependency or material conflict can change which steps actually run.

The estimate assumes simultaneous peak draw on recognized propellers, jets, ion drives and wheels. New placements are modeled for standard boat propellers. Other loads use current demand. Check sustained operation to account for changing engine capacity, intermittent loads and power priority. Fuel duration assumes full draw without replenishment.

## Review existing designs and tune the full vehicle

When a proposal exceeds 256 operations, `fit_propulsion` and `configure_vehicle` with `tuning` return all suggested operations, set `Forecast` to null and explain the limit in `Warnings`. Without `tuning`, `configure_vehicle` skips the forecast at any size. Review the full proposal with `preview_edit`.

On a live blueprint, check the spawn or inspection advice and run `commission_ship`. For a captured subsystem, `stamp_assembly` returns the existing vehicle assessment and projected drive budget for plans up to 256 steps. It carries supported captured settings forward. Inspect the receipt and commission again after placement. These reviews leave imported files and presets unchanged.

Omit `tuning` from `configure_vehicle` to leave propulsion alone. Include `tuning: {}` for the default drive proposal, or choose settings such as these.

```json
{
  "shipId": "<live ship id>",
  "vehicleProfile": "land",
  "tuning": {
    "yawAssist": 0.5,
    "reservePercent": 20,
    "powerLimit": 2,
    "wheelSteeringAngle": 25,
    "surfaceScale": 0.75,
    "exclude": [{ "grid": "main", "cell": [0, -1, -6] }]
  }
}
```

The plan checks the main grid's eligible axial drives. It retains wheel mapping, offers steering limits where supported and checks unassigned translation axes for the profile. Inspect specialized stabilization settings separately. Use `exclude` for a single proposal or set `lockedDrives` in `design_brief` for continuing protection. Review any missing or locked equipment before accepting.

## Authorize bounded adjustments

Include this field alongside nonempty `operations` in a local `preview_edit`. Use actual grid IDs and block roots. Child grid IDs are numeric. For example, `042` and `42` identify the same grid for drive locks, exclusions and adaptive targets. Review the profile, drive identities and limits before applying the preview under ship approval.

```json
{
  "adaptivePlan": {
    "profile": "surface_ship",
    "drives": [{ "cell": [-3,-6,-37] }, { "cell": [3,-6,-37] }],
    "reservePercent": 20,
    "minPowerFraction": 0.7,
    "maxPowerFraction": 1,
    "maxYawAssist": 0.5,
    "targetTurnRate": 6,
    "sampleSeconds": 5
  }
}
```

After verification, the mod may keep executing that approved policy while disconnected. It samples the load and geometry twice before responding to a change and adjusts up to eight drives per batch. Power fractions are relative to the verified baseline. Optional turn rate is in degrees per second and requires yaw permission. Differential yaw targets eligible manual axial drives. The policy pauses on replacement or conflicting configuration changes. Review `TuningState` and its latest operation ID.

During the session, `save_blueprint` uses a detached copy with the baseline settings. To retain temporary adjustments explicitly pass `promoteTuning: true` and the matching `tuningRevision` from `TuningState.Revision`. Promotion stops the policy. Saving through the game UI bypasses the mod and can capture temporary settings.

If a temporarily adjusted drive disappears, the first save pauses adaptation and lists the affected roots. This also applies to missing tracked drives when the last adjustment is unverified. Review that list with the player. To retire those records, repeat the confirmed save with the returned `tuningRevision` and `promoteTuning: false`. A changed list requires fresh review. Retirement takes effect after file verification. A replacement keeps its own settings and the saved copy uses the original baselines of the surviving drives. Repair or restore a displaced or damaged original before saving. Promote remaining temporary settings separately if desired.

## Measure handling

Use `commission_ship` with `vehicleProfile` and `mode: "baseline"`, operate the vehicle for at least ten simulation seconds, then read the result. Repeat with `mode: "compare"` under comparable load. Test port and starboard separately to avoid cancelling signed yaw rates. The report includes signed speed, altitude span, steering samples, wheel contact and profile-specific trials. The player or existing AI supplies the inputs.

## Configure individual blocks

Inspect an installed block with `describe_block` or `inspect_region`. Use string settings on a `configure` step in `preview_edit`.

| Setting | Accepted values |
|---|---|
| controllerMode | waterSimple or air on a standard vehicle controller |
| wirelessChannel | 0 disables, 1 through 9 select a channel |
| autoControl | On or Off |
| powerScale | Native drive limits shown by inspection |
| yawScale, pitchScale, rollScale, forwardScale, rightScale, upScale, mainScale | Native response ranges, usually −1 through 1. Set autoControl to Off for manual axes |

A matching channel also requires a physical AI connection and sufficient processing. Verify the sensor and controller links in `inspect_ai`. After a drive change, compare `inspect_systems` before and after player-controlled throttle, steering and reverse tests. A valid configuration alone cannot prove a vessel will follow a waypoint.
