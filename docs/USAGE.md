# Designer and voice guide

Build independent ships with F8, a terminal or an MCP client. This Windows x64 package includes the C# companion and the matching From the Depths 4.4.5 mod. Live tools use protocol 7. Install the matching companion and mod together. The 0.8.0 candidate needs solo and multiplayer Designer trials on disposable copies.

Start with the [engineering guide](ENGINEERING.md) to set a ship's requirements, check controls and power, review damage or run a sea trial. See [vehicle profiles](VEHICLES.md), [hull inspection and shaping](GEOMETRY.md) and [assembly editing](ASSEMBLIES.md) for worked examples. The [native editing guide](LIVE-EDITING.md) covers applying, verifying and undoing edits, combat systems and named blueprint saves.

Preset names such as **Sirocco** are labels for the starting designs. Each new ship gets its own name. In chat, the assistant invents one from the preset's theme and your request. Ask for the preset's name if you want to keep it. F8 and the terminal pick a name from the same theme: winds for sleek, stones for armored and birds for fast. They skip names of live ships and saved designs. The numbers in the preview identify positions. Use “Make ship two longer” before spawning or use the ship’s unique `ShipId` afterward. Personal saves and live copies keep their source names by default.

In chat, edits go to the ship you are building. Outside build mode they go to the one in view or closest to you. `inspect_construct` and `list_ships` report it as `CurrentShip`.

## First launch

1. Save your work and close the game when ready. Quit any earlier voice companion. Follow the [setup instructions](../README.md) for **Install.ps1** or run **Install-Mod.cmd** from the build folder. The installer refuses to update a running game, verifies the mod identity and backs up the previous three files under `FtdMcpBackups` in the player folder. It leaves the vehicle library alone.
2. Start Neter Designer. Look across open water outside build mode, with room for the largest hull. Run `.\ftdmcp.exe --voice --speak` from the companion folder or start **Start-Voice.cmd** from the portable ZIP. Wait for **Voice ready**.
3. Hold **F8**, pause briefly, say **“Build two sleek frigates”** and release. Check the two preview positions. Say **“Make ship two longer”** for a 67 m variant alongside the 57 m original. Say **“Cancel”** to start over, or **“Build it”** to submit both ships. You can issue another request after each group.
4. For a single hull try **“Build a new sleek cruiser”**. You can say **“Make it longer”**, **“Make it shorter”**, **“Make it wider”** or **“Make it narrower”** before spawning. Each change adjusts length by 10 m or beam by 2 m.
5. Press **B** on the ship to edit it. Save your work in Designer or use `save_blueprint`. Later saves go [over the same design](LIVE-EDITING.md#save-the-current-design). A later request for the same preset starts fresh.

The [interactive fleet gallery](../fleet/gallery.html) has plan, profile and cross-section views for [all 18 starting designs](../fleet/DESIGNS.md). Pick sleek, armored or fast with corvette, frigate, destroyer, cruiser, battleship or [submarine](../fleet/DESIGNS.md#try-a-submarine). The original hull definitions stay read-only. Each new copy gets sloped exterior plating, a metal bottom, one pump, manual helm and chair, two fuel engines, two fuel boxes, propellers and a rudder. Walk through the aft wheelhouse opening. Use the hatch and ladder for the engine room. FtD controls material supply. No weapons, AI or PID are fitted.

![Mistral deck plan and profile](../fleet/Mistral.png)

The terminal accepts the same phrases. Type `quit` to stop the listener. Windows speech recognition uses a fixed English grammar and the default microphone while F8 is held. F8 works across applications. Speech synthesis reads the result aloud. Omit `--speak` to silence it. Run `ftdmcp.exe --demo --voice --speak` to try the commands on an isolated in-memory board.

## Marker-based deck preview

Point the build marker at an **empty cell next to the hull** and align its local forward axis. Turn off mirroring for a first test. Keep the marker still while speaking.

| Say | Effect |
| --- | --- |
| Make the bow longer | Preview a single 4 m metal beam at the marker. Choose the bow yourself. |
| Extend this deck four meters forward in metal | Preview the same beam. |
| Deck eight by three alloy | Preview a rectangular extension. |
| Make it two meters instead | Change only the pending deck length. |
| Inspect | Read the current preview. |
| Cancel | Clear the pending preview or disarm this mod’s selected prefab. |
| Build it | Load the native prefab at the cursor. Check it and **click to place**. |
| Undo that | Direct you to Designer’s native undo. Check the last action before Ctrl+Z. |

Choose 1–16 m length, odd width 1–9 m, metal, wood or alloy. Moving the marker, changing constructs or another player filling a cell invalidates a pending deck. Once selected, the native prefab can move and may stay selected after placement. F9 previews one beam, Shift+F9 two beams, F10 accepts the preview and Left Shift+F10 cancels. Whole-hull resizing applies only before spawn. Native placement, mirrors, permissions and undo still need a live host and guest test.

## Iterate with MCP

**Compare a saved ship with a preset.** Call `inspect_construct` to get the current `Target`, `PreviewId`, marker and first page of live team ships. Use `list_blueprints` with `{"query":"Sirocco Rounded"}` to find a personal save. The result supplies a `FileId`. Use `list_schematics` for preset IDs. Pass the following arguments to `preview_fleet` after replacing the placeholders.

```json
{
  "target": "<Target>",
  "ships": [
    { "designId": "sleek-frigate", "requirements": { "fixedBeam": 11, "maxPumps": 1 } },
    { "fileId": "<FileId>" }
  ]
}
```

1. Choose one source per member. A `designId` generates a new preset copy. A `fileId` loads a saved personal vehicle. A `shipId` snapshots your own live ship, including its current edits. Save files and source ships remain untouched. Give copies short names of up to 40 letters, digits, spaces, hyphens or underscores.
2. Use `adjust_ship` with the returned `target`, `previewId`, `member: 1` and `adjustment: "longer"` to revise only the first member. Member numbers start at one. Dimensions and requirements apply to generated presets only. Imported copies keep their layout.
3. Check the updated preview with the player. Use `cancel_preview` to discard it. Only after confirmation, call `apply_build` with the latest `target` and `previewId`. It submits the **whole group**. A host may accept only some requests. Check `Ok`, `Message` and `Ships`. **Never retry a timeout or partial result blindly.** Spawning has no MCP undo.
4. Use `list_ships` with an optional name `query` to verify arrival. Use `ShipId` to distinguish identical names. Ship and file lists return up to six entries. Pass `NextOffset` as `offset` with the same query to continue. Refresh IDs after a reload or a file change.
5. Call `inspect_ship` with `shipId` for block count, grid bounds, motion, power and supply. Call again after six seconds at rest for `TrialSamples` and `Advice`. Use `select_ship` with `target` and `shipId` to focus the camera, or add `build: true` to edit. Use the new `Target` after moving.
6. For a known empty local cell, call `preview_deck` with `target`, `shipId`, `cell` as an integer [x, y, z] array, `length`, `width` and `material` to select and preview together. Otherwise position the marker in B mode, inspect and omit both `cell` and `shipId`. Confirm, call `apply_build`, then **click in Designer**. Use native undo for a placed deck. To keep both versions, preview a copy by `shipId` before editing.

**Protect the brief.** For one generated ship, use `review_ship` with a design ID, optional length and beam, then pass the same inputs and requirements to `preview_ship` with the current target. The review estimates mass center and reports engine room and helm locations. Hull length excludes protruding equipment. Use `OverallLength` for clearance.

```json
{
  "target": "<Target>",
  "designId": "sleek-cruiser",
  "length": 119,
  "beam": 17,
  "requirements": { "fixedBeam": 17, "minPadDiameter": 7, "maxPumps": 1 }
}
```

The mod checks `fixedLength`, `fixedBeam`, `minPadDiameter` for every pad and `maxPumps` on each generated revision. Rejected adjustments preserve the valid preview. F8, terminal and MCP share these limits while that preview exists. Cancel first to change the brief. After spawning, use `design_brief` for each live ship. Measure the complete main grid before setting live dimensions. Pad size is a preset constraint. A named MCP blueprint save also stores the live brief locally.

**Float checks.** Each inspection starts or extends an 18-second watch for that ship. The mod keeps at most 12 readings about a second apart. A block-count change resets the sample. The checks flag a five-degree list or trim toward one side in at least 80% of readings, or roll reaching eight degrees in both directions. These are prompts to investigate. Let the ship settle after spawning, check supply and flooding, and compare one change at a time in similar waves.

**Placement limits.** By default preview up to four ships totaling 200,000 blocks, including subconstructs. Any connected agent can add `"override": true` at the top level of `preview_fleet` to bypass both budgets for that preview. The setting carries through `adjust_ship` and resets on a new preview. Check `LimitsOverridden` and `PreviewBlocks`. Very large requests can freeze the game or exhaust memory. Game permissions, ship requirements, placement clearance, the bridge packet size and machine resources still apply. Repeat as many groups as the session can handle.

The mod tries separated broadside rows in front of the camera and checks occupied ship bounds again before submitting. Check for land, large attachments and moving traffic yourself. Imported previews use simplified main-hull boxes, sampled above 50,000 main blocks. The game receives the full native blueprint. Docked vehicles are excluded from live copies. Multiplayer depends on the host’s spawn permissions. Use matching versions on each seat and test with disposable ships first.
