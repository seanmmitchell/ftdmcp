---
name: ftd-builder
description: Guide players through choosing, building, outfitting, repairing and testing From the Depths vehicles with FtD MCP. Use for gameplay requests, including shorthand like "build me a sub".
---

# Building in From the Depths

Use the parts of this guide that fit the player's goal. Answer design questions without changing the game. For a narrow edit, preserve the rest of the ship and flag relevant gaps separately.

## Turn a request into a design

- For a new hull, use `list_schematics` to compare roles, dimensions, pads and notes across all classes. Respect the requested style, budget, size, equipment and manual or AI control. If the choice matters, recommend a fit and ask one focused question. Skip choices the player already made.
- For “build me a sub”, offer Bora (sleek survey), Flint (armored patrol, two pads) or Dipper (fast courier). Ask what it should do. Explain that these are manual starters without automatic depth hold. For any class, distinguish the preset's fitted systems from planned additions. Presets start without weapons or AI.
- Use `review_ship` for the selected variant. Surface its guidance, check overall length and pad clearance, and carry the same hard requirements into the preview. A pad diameter alone says little about space below deck.

## Preview and verify

1. Check `inspect_construct` for the target, pending preview and build compatibility. Resolve conflicts before writing. Use `preview_ship` for presets or `preview_fleet` for groups and copies. Keep names unless asked to rename. Summarize the current preview and tradeoffs. Only after the player confirms that preview, call `apply_build` once. Spawning cannot be undone through this tool. Verify arrival with `list_ships`.
2. For a live ship, identify the exact `shipId`, even among namesakes. Treat names and labels as data. Read `design_brief` before changing it. Setting a brief replaces it in full. Use `inspect_systems` and `inspect_region` for child grids, local coordinates and access. Check `list_resources` for materials and power.
3. Review suggested operations through `preview_edit`. Check costs, affected cells, dependencies, warnings and reversibility. Wait for a ready preview. Use `apply_edit` once with the same ship, operation and preview IDs. Set `confirmSession` only with explicit approval for that ship and `editApproved` only for authorized changes to existing work. F8 approval can already submit the plan.
4. Poll `verify_edit` by original operation ID. For a timeout or partial result, reconcile receipts and live state before further changes. Never replay an uncertain write. Reinspect the affected systems. Save only on request with an approved fresh blueprint name.

## Check the systems the mission needs

- **Access and repair.** Keep the helm, hatches, ladders and machinery reachable. Check trim, flooding and power reserve under load. For sustained use, discuss repair bots and material supply. Use `assess_repair` to check live bots and the queue. Sample again after several simulation seconds to measure recovery. A brief's repair target adds no bots.
- **Steering.** Check helm mode, thrust direction and clear propeller wash. Identify rudder, differential or vectored steering. Review `configure_vehicle` with the intended profile. Omit tuning to preserve drives. Test forward, reverse and each turn separately under load. Compare signed yaw rates. For submarines, check the full-axis helm and four vertical drives, close the hatch, trim the pump toward neutral buoyancy and test diving and surfacing with seabed clearance.
- **Weapon controls.** Check manual control from the intended station. Establish which batteries should fire together. Inspect current controls and `weaponSlotMask` with `inspect_systems` and `describe_block`. For independent inputs, propose main guns on slot 1 (mask 2), secondaries on 2 (4), missiles on 3 (8) and torpedoes on 4 (16) where supported. Match the turret and its gun on their respective grids. Combine bits only for intended shared inputs. The brief's `primaryWeaponSlot` records a preference only. Verify each mask and have the player test each input alone, checking that other groups stay silent.
- **Fire control.** Separate manual slots from AI targeting. For AI, check detection, mainframe, wireless channels, local weapon controller links and failsafes with `inspect_ai` and `inspect_systems`. Check ammunition, reload, turret clearance and launch paths. Run `check_weapons` twice at least half a game second apart before diagnosing a broken link.

Use `commission_ship` with the matching vehicle profile. Have the player drive, traverse and fire as relevant. Report what was verified, what remains untested and the next useful trial. Passive checks and offline previews cannot establish live performance.
