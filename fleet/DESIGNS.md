# Eighteen starter ships

Try **“Build a new sleek cruiser”** to start with **Mistral**. Its low, narrow bridge leaves room for a walkway on both sides. A 9 m pad sits aft, with 9 m and 7 m pads forward. Try widening the bridge wings by one block on each side, then walk the deck to check clearance before adding another level.

These names label the starting designs. Each ship you build from one gets its own name.

Use a style and a class to choose a starting shape. Each ship leaves room for your own equipment. The pad sizes mark space on deck. Check the available depth before cutting through a deck for a module. Test the fitted propulsion, power and controls along with flotation, trim and turning in Designer. Style names describe design intent. Speed and protection depend on how you finish the ship.

Open the [interactive gallery](gallery.html) to compare the sloped sides and bow, then inspect sections through the machinery and helm. Each working copy has an aft wheelhouse opening, two metres of headroom, a helm seat and a manual controller. Open the hatch and use the ladder to reach the aisle between the two fuel engines. There are two fuel boxes. Material availability comes from the game. All ships have a rudder. Surface ships carry 2, 4, 6, 10 or 16 propellers in ascending class order.

## Choose a hull

- **Sleek** ships have tapered ends and a low profile. Their names come from winds and storms.
- **Armored** ships have broad shoulders and a metal hull. Look for stones and minerals.
- **Fast** ships have a wide stern, a fine bow and an aft bridge. Each carries a bird's name.

Dimensions are length × beam × keel-to-deck depth in metres. Pad diameters run from stern to bow, also in metres.

| Class | Style | Name | Dimensions | Pads | First change to try |
| --- | --- | --- | --- | --- | --- |
| Corvette | Sleek | Zephyr | 37 × 9 × 4 | 5 | Build a lookout on the bridge roof. |
| Corvette | Armored | Slate | 41 × 11 × 5 | 5, 5 | Fit matching modules at opposite ends. |
| Corvette | Fast | Swift | 45 × 9 × 4 | 3, 3 | Turn the small pads into cargo stations. |
| Frigate | Sleek | Sirocco | 57 × 11 × 5 | 5, 5 | Add a rescue raft aft. |
| Frigate | Armored | Jasper | 61 × 15 × 6 | 7, 5, 7 | Join the aft stations with a repair bay. |
| Frigate | Fast | Tern | 65 × 11 × 5 | 5, 3 | Give the forward lookout a sensor mast. |
| Destroyer | Sleek | Gale | 79 × 13 × 6 | 5, 7, 5 | Step the bridge roof back one layer at a time. |
| Destroyer | Armored | Onyx | 85 × 17 × 7 | 9, 7, 9, 5 | Add matching galleries beside the bridge. |
| Destroyer | Fast | Merlin | 89 × 13 × 6 | 7, 5, 3 | Compare the propeller wash on both sides. |
| Cruiser | Sleek | Mistral | 109 × 17 × 8 | 9, 9, 7 | Extend both bridge wings. |
| Cruiser | Armored | Basalt | 117 × 23 × 9 | 11, 11, 11, 7 | Partition the wide midsection into separate bays. |
| Cruiser | Fast | Osprey | 123 × 17 × 8 | 9, 7, 5, 3 | Split the stern into two drive rooms. |
| Battleship | Sleek | Tempest | 145 × 25 × 10 | 11, 13, 13, 9 | Add a terraced upper deck that follows the bow. |
| Battleship | Armored | Obsidian | 155 × 31 × 12 | 15, 15, 15, 11 | Reserve vertical access beneath all four pads. |
| Battleship | Fast | Peregrine | 165 × 25 × 10 | 13, 11, 9, 7 | Test the stern layout before adding bow weight. |
| Submarine | Sleek | Bora | 69 × 9 × 8 | 3 | Fit a survey sensor ahead of the sail. |
| Submarine | Armored | Flint | 83 × 13 × 10 | 5, 5 | Balance equipment across the two pads. |
| Submarine | Fast | Dipper | 57 × 9 × 8 | 3 | Try a low cargo bay under the forward pad. |

## Try a submarine

Say **“Build a new sleek submarine”** or use `sleek-submarine`, `armored-submarine` or `fast-submarine` with `preview_ship`. Each has a rounded hull, a narrow sail, two stern screws and two pairs of vertical propellers under the hull. Keep the water below both pairs clear.

These are manual starters without automatic depth hold. On a live copy, use [`configure_vehicle`](../docs/VEHICLES.md#select-a-vehicle-profile) with `vehicleProfile: "submarine"` and `tuning: {}` to review the full-axis helm and drive settings. Check the proposed edits before applying them. Close the hatch, adjust the pump for near-neutral buoyancy and test diving and surfacing with seabed clearance. Use `commission_ship` with the same profile to check all four vertical drives and measure depth changes.

## Make a personal variant

Each preview starts from a copy. Use “Make it longer” for 10 m more length or “Make it wider” for 2 m more beam. The reverse commands are “Make it shorter” and “Make it narrower”. Check the pad sizes after resizing. Once you say “Build it”, point at your ship, press B and save your changes in Designer. The next request for the same style and class starts from the same baseline.

To compare two variants, say “Build two sleek frigates” and then “Make ship two longer”. Use the [MCP workflow](../docs/USAGE.md#iterate-with-mcp) to compare different classes, bring in a saved blueprint or duplicate one of your live ships before editing.

Each starter has one air pump and a metal bottom. Hulls at least 7 m deep also have a lead keel. Leave the pump in contact with the interior air when adding equipment. Check for flooding after cutting through the deck. If the ship lists, compare port and starboard loads. For excessive roll, try moving heavy components lower. Check trim and stability again in waves before adding active controls.
